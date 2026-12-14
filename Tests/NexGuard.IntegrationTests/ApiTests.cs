using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static HttpRequestMessage Ingest(string? key, params object[] logs)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs }) };
        if (key is not null) req.Headers.Add("X-API-Key", key);
        return req;
    }

    private static async Task<Paged> SearchAsync(HttpClient c, string query = "")
    {
        var res = await c.GetAsync("/api/logs" + query);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<Paged>(ApiFactory.Json))!;
    }

    private sealed record Paged(List<LogDto> Items, long Total);

    [Fact]
    public async Task One_organization_can_never_see_or_change_another_organizations_data()
    {
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var appA = await a.CreateAppAsync("Billing");
        var keyA = await a.CreateKeyAsync(appA.Id);
        (await a.Client.SendAsync(Ingest(keyA.Secret, new { message = "secret-of-A", level = "error" }))).EnsureSuccessStatusCode();

        // A sees its own log.
        Assert.Equal(1, (await SearchAsync(a.Client, "?search=secret-of-A")).Total);

        // B sees nothing: not unfiltered, and not by naming A's application id.
        Assert.Empty((await SearchAsync(b.Client)).Items);
        Assert.Empty((await SearchAsync(b.Client, $"?applicationId={appA.Id}")).Items);
        Assert.Empty((await SearchAsync(b.Client, "?search=secret-of-A")).Items);

        // B cannot list, read, mutate or delete A's resources: all indistinguishable from "does not exist".
        Assert.Empty(await b.Client.GetFromJsonAsync<List<ApplicationDto>>("/api/applications", ApiFactory.Json) ?? []);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/applications/{appA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/applications/{appA.Id}/api-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"/api/applications/{appA.Id}/api-keys", new CreateApiKeyRequest("evil"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"/api/applications/{appA.Id}/api-keys/{keyA.Key.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"/api/applications/{appA.Id}")).StatusCode);

        // ...and A's key still works afterwards.
        Assert.Equal(HttpStatusCode.Accepted, (await a.Client.SendAsync(Ingest(keyA.Secret, new { message = "still-works" }))).StatusCode);
    }

    [Fact]
    public async Task Ingestion_requires_a_valid_active_key_and_derives_tenant_from_it()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var appA = await a.CreateAppAsync();
        var appB = await b.CreateAppAsync();
        var keyA = await a.CreateKeyAsync(appA.Id);
        var anon = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(Ingest(null, new { message = "x" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(Ingest("nxm_not-a-real-key", new { message = "x" }))).StatusCode);
        // A user JWT is not an ingestion credential.
        var asJwt = Ingest(null, new { message = "x" });
        asJwt.Headers.Authorization = new AuthenticationHeaderValue("Bearer", a.Auth.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(asJwt)).StatusCode);

        // The payload cannot choose the tenant/application: extra fields are ignored, data lands in the key's app.
        var ok = await anon.SendAsync(Ingest(keyA.Secret, new { message = "hello", level = "warn", organizationId = b.OrgId, applicationId = appB.Id }));
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        var logsA = await SearchAsync(a.Client, "?levels=Warning");
        Assert.Single(logsA.Items);
        Assert.Equal(appA.Id, logsA.Items[0].ApplicationId);
        Assert.Empty((await SearchAsync(b.Client)).Items);

        // Receiving data flips the app to Healthy.
        Assert.Equal("Healthy", (await a.Client.GetFromJsonAsync<ApplicationDto>($"/api/applications/{appA.Id}", ApiFactory.Json))!.Health);

        // Revoking the key stops ingestion immediately.
        Assert.Equal(HttpStatusCode.NoContent, (await a.Client.DeleteAsync($"/api/applications/{appA.Id}/api-keys/{keyA.Key.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(Ingest(keyA.Secret, new { message = "x" }))).StatusCode);
    }

    [Fact]
    public async Task Api_key_secret_is_shown_once_and_only_its_hash_is_stored()
    {
        var t = await factory.RegisterTenantAsync();
        var app = await t.CreateAppAsync();
        var created = await t.CreateKeyAsync(app.Id);

        Assert.StartsWith("nxm_", created.Secret);
        var listJson = await t.Client.GetStringAsync($"/api/applications/{app.Id}/api-keys");
        Assert.DoesNotContain(created.Secret, listJson);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = db.ApiKeys.Single(k => k.Id == created.Key.Id);
        Assert.NotEqual(created.Secret, stored.KeyHash);
        Assert.Equal(TokenService.Sha256Hex(created.Secret), stored.KeyHash);
    }

    [Fact]
    public async Task Refresh_token_rotates_and_reusing_an_old_one_revokes_the_whole_session()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = $"r{Guid.NewGuid():N}@example.com";
        var cookie1 = CookieFrom(await factory.RegisterVerifiedAsync(client, email));

        async Task<HttpResponseMessage> Refresh(string cookie)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
            req.Headers.Add("Cookie", cookie);
            return await client.SendAsync(req);
        }

        var second = await Refresh(cookie1);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var cookie2 = CookieFrom(second);
        Assert.NotEqual(cookie1, cookie2);

        // Replaying the already-rotated token is rejected AND burns the family, including the legitimate newest token.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(cookie1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(cookie2)).StatusCode);
    }

    [Fact]
    public async Task Logout_invalidates_the_refresh_token()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = CookieFrom(await factory.RegisterVerifiedAsync(client, $"l{Guid.NewGuid():N}@example.com"));

        var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);

        var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        refresh.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(refresh)).StatusCode);
    }

    [Fact]
    public async Task Registration_and_login_enforce_basic_rules()
    {
        var c = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = $"d{Guid.NewGuid():N}@example.com";
        var body = new RegisterRequest(email, "Passw0rd!123", "D", "Org");

        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/register", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/auth/register", body with { Email = email.ToUpperInvariant() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/register", body with { Email = "x@y.com", Password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "wrong-password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody@example.com", "Passw0rd!123"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "Passw0rd!123"))).StatusCode); // not verified yet
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/applications")).StatusCode);
    }

    [Fact]
    public async Task Viewers_can_read_but_not_create_applications_or_keys()
    {
        var owner = await factory.RegisterTenantAsync();
        var app = await owner.CreateAppAsync();

        // Add a Viewer to the owner's organization directly (invitations arrive in a later chunk).
        var viewerEmail = $"v{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = new User { Email = viewerEmail, DisplayName = "Viewer", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Passw0rd!123"), EmailVerifiedAt = DateTime.UtcNow };
            db.Users.Add(u);
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = owner.OrgId, UserId = u.Id, Role = OrgRole.Viewer });
            await db.SaveChangesAsync();
        }

        var c = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var login = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(viewerEmail, "Passw0rd!123"));
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        Assert.Equal(OrgRole.Viewer, auth.User.Role);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/applications", new CreateApplicationRequest("Nope", null, AppEnvironment.Testing, null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"/api/applications/{app.Id}/api-keys", new CreateApiKeyRequest("nope"))).StatusCode);
    }

    private static string CookieFrom(HttpResponseMessage res)
    {
        var header = res.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("nxm_rt="));
        return header.Split(';')[0];
    }
}

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using dSecure.Infrastructure;
using Npgsql;
using dSecure.API.Contracts;

namespace dSecure.IntegrationTests;

/// <summary>
/// Boots the real API against a throwaway PostgreSQL database (created and migrated per test class, dropped afterwards).
/// Requires the local PostgreSQL (localhost:5432, role dsecure with CREATEDB); override with DSECURE_TEST_PG.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private static string Admin => Environment.GetEnvironmentVariable("DSECURE_TEST_PG")
        ?? "Host=localhost;Port=5432;Username=dsecure;Password=dsecure_dev_password";

    private readonly string _dbName = $"dsecure_test_{Guid.NewGuid():N}";

    public ApiFactory()
    {
        using var conn = new NpgsqlConnection($"{Admin};Database=postgres");
        conn.Open();
        using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\"", conn);
        cmd.ExecuteNonQuery();
    }

    public string ConnectionString => $"{Admin};Database={_dbName}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", ConnectionString);
        builder.UseSetting("Jwt:Key", "integration-tests-only-signing-key-0123456789");
        builder.UseSetting("Auth:SecureCookies", "false");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("SuperAdmin:Email", AdminEmail);
        builder.UseSetting("SuperAdmin:Password", Password);
        builder.UseSetting("SuperAdmin:RequireMfa", "false");
        builder.UseSetting("Retention:Enabled", "false"); // tests call RetentionProcessor themselves
        builder.UseSetting("RateLimit:AuthPerMinute", "100000");
        // Tests drive evaluation cycles themselves; the background worker stays off. Webhooks target a local receiver.
        builder.UseSetting("Alerts:Enabled", "false");
        builder.UseSetting("Alerts:AllowPrivateWebhookTargets", "true");
        // Verification links are built from this; the email worker stays off (tests read the outbox directly).
        builder.UseSetting("App:PublicUrl", "http://localhost:3000");
        builder.UseSetting("Email:Enabled", "false");
        builder.UseSetting("Security:FeedsEnabled", "false"); // no downloads from tests
        builder.UseSetting("Monitoring:Enabled", "false"); // tests run the checks themselves
        builder.UseSetting("Vulnerabilities:Enabled", "true");
        builder.UseSetting("Reports:Enabled", "false");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        NpgsqlConnection.ClearAllPools();
        using var conn = new NpgsqlConnection($"{Admin};Database=postgres");
        conn.Open();
        using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE)", conn);
        cmd.ExecuteNonQuery();
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Registers a brand-new user + organization, verifies the email, signs in and returns an authenticated client.</summary>
    public async Task<Tenant> RegisterTenantAsync(string orgName = "Org")
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var email = $"u{Guid.NewGuid():N}@example.com";
        var login = await RegisterVerifiedAsync(client, email, orgName);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new Tenant(client, auth, email);
    }

    public const string AdminEmail = "root@platform.test";
    public const string Password = "Passw0rd!123";

    /// <summary>The real path a new user takes: register, follow the emailed link, sign in. Returns the login response.</summary>
    public async Task<HttpResponseMessage> RegisterVerifiedAsync(HttpClient client, string email, string orgName = "Org")
    {
        var reg = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, Password, "Tester", orgName));
        reg.EnsureSuccessStatusCode();
        var verify = await client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(await VerificationTokenAsync(email)));
        verify.EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password));
        login.EnsureSuccessStatusCode();
        return login;
    }

    /// <summary>Reads the verification token out of the newest queued email for this address (the worker is off in tests).</summary>
    public async Task<string> VerificationTokenAsync(string email)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var body = await db.EmailMessages.Where(m => m.ToAddress == email).OrderByDescending(m => m.CreatedAt).Select(m => m.TextBody).FirstAsync();
        return Regex.Match(body, @"token=([A-Za-z0-9_-]+)").Groups[1].Value;
    }
}

public sealed record Tenant(HttpClient Client, AuthResponse Auth, string Email)
{
    public Guid OrgId => Auth.User.OrganizationId;

    public async Task<ApplicationDto> CreateAppAsync(string name = "App")
    {
        var res = await Client.PostAsJsonAsync("/api/applications", new CreateApplicationRequest(name, null, dSecure.Domain.AppEnvironment.Production, null, null));
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ApplicationDto>(ApiFactory.Json))!;
    }

    public async Task<CreatedApiKeyResponse> CreateKeyAsync(Guid appId, string name = "key")
    {
        var res = await Client.PostAsJsonAsync($"/api/applications/{appId}/api-keys", new CreateApiKeyRequest(name));
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(ApiFactory.Json))!;
    }
}

/// <summary>Helpers for the account-management tests: cookies, second factor, joining an organization by invitation.</summary>
public static class AccountTestHelpers
{
    public static async Task<(HttpResponseMessage Response, string? Cookie)> LoginRawAsync(this ApiFactory f, string email, string password, string? mfaCode = null)
    {
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var res = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password, mfaCode));
        string? cookie = null;
        if (res.Headers.TryGetValues("Set-Cookie", out var values))
            cookie = values.FirstOrDefault(v => v.StartsWith("nxm_rt="))?.Split(';')[0];
        return (res, cookie);
    }

    /// <summary>Signs in and returns an authenticated client that also carries the refresh cookie (so "current session" is known).</summary>
    public static async Task<(Tenant Tenant, string Cookie)> LoginAsync(this ApiFactory f, string email, string password = ApiFactory.Password, string? mfaCode = null)
    {
        var (res, cookie) = await f.LoginRawAsync(email, password, mfaCode);
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return (new Tenant(client, auth, email), cookie!);
    }

    public static Task<HttpResponseMessage> RefreshAsync(this ApiFactory f, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        req.Headers.Add("Cookie", cookie);
        return f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(req);
    }

    /// <summary>Invites a brand-new address into the owner's organization and completes the "create my account" flow. Returns that user, signed in.</summary>
    public static async Task<Tenant> JoinAsync(this Tenant owner, ApiFactory f, dSecure.Domain.OrgRole role)
    {
        var email = $"m{Guid.NewGuid():N}@example.com";
        (await owner.Client.PostAsJsonAsync("/api/invitations", new CreateInvitationRequest(email, role), ApiFactory.Json)).EnsureSuccessStatusCode();
        var token = await f.VerificationTokenAsync(email);
        var accept = await f.CreateClient().PostAsJsonAsync("/api/invitations/accept-new-account", new AcceptNewAccountInvitationRequest(token, "Joiner", ApiFactory.Password));
        accept.EnsureSuccessStatusCode();
        return (await f.LoginAsync(email)).Tenant;
    }
}

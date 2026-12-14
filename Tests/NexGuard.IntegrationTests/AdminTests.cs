using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexGuard.API.Contracts;
using NexGuard.Domain;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class AdminTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<Tenant> AdminAsync() => (await factory.LoginAsync(ApiFactory.AdminEmail)).Tenant;

    private static async Task<string?> CodeOf(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    private static async Task<HttpResponseMessage> IngestAsync(HttpClient anon, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs = new[] { new { message = "hello" } } }) };
        req.Headers.Add("X-API-Key", key);
        return await anon.SendAsync(req);
    }

    [Fact]
    public async Task Only_the_configured_super_admin_can_use_the_admin_api()
    {
        var customer = await factory.RegisterTenantAsync();
        var admin = await AdminAsync();

        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/api/admin/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/admin/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/admin/organizations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.PostAsJsonAsync($"/api/admin/organizations/{customer.OrgId}/suspend", new ReasonRequest("because"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/admin/overview")).StatusCode);

        var me = (await customer.Client.GetFromJsonAsync<AdminMeDto>("/api/admin/me", ApiFactory.Json))!;
        Assert.False(me.IsSuperAdmin);
        Assert.False(me.Allowed);
        Assert.True((await admin.Client.GetFromJsonAsync<AdminMeDto>("/api/admin/me", ApiFactory.Json))!.Allowed);

        // With MFA required, a super admin who has not enabled it is refused until they do.
        using var strict = factory.WithWebHostBuilder(b => b.UseSetting("SuperAdmin:RequireMfa", "true"));
        var login = await strict.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(ApiFactory.AdminEmail, ApiFactory.Password));
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        var client = strict.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/overview")).StatusCode);
        var strictMe = (await client.GetFromJsonAsync<AdminMeDto>("/api/admin/me", ApiFactory.Json))!;
        Assert.True(strictMe.MfaRequired);
        Assert.False(strictMe.Allowed);
    }

    [Fact]
    public async Task Suspending_an_organization_locks_out_members_and_ingestion_until_lifted()
    {
        var customer = await factory.RegisterTenantAsync();
        var key = await customer.CreateKeyAsync((await customer.CreateAppAsync()).Id);
        var admin = await AdminAsync();
        var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await IngestAsync(anon, key.Secret)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync($"/api/admin/organizations/{customer.OrgId}/suspend", new ReasonRequest("no"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsJsonAsync($"/api/admin/organizations/{customer.OrgId}/suspend", new ReasonRequest("Unpaid invoice"))).StatusCode);

        var blocked = await customer.Client.GetAsync("/api/applications");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("org_suspended", await CodeOf(blocked));
        Assert.Equal(HttpStatusCode.Unauthorized, (await IngestAsync(anon, key.Secret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/auth/me")).StatusCode); // can still see who they are / switch organization

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsync($"/api/admin/organizations/{customer.OrgId}/unsuspend", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await IngestAsync(anon, key.Secret)).StatusCode);

        var audit = (await admin.Client.GetFromJsonAsync<PlatformAuditPageDto>($"/api/admin/audit?organizationId={customer.OrgId}", ApiFactory.Json))!;
        Assert.Contains(audit.Items, e => e.Action == "org.suspended" && e.Detail == "Unpaid invoice" && e.ActorEmail == ApiFactory.AdminEmail);
        Assert.Contains(audit.Items, e => e.Action == "org.unsuspended");
    }

    [Fact]
    public async Task Disabling_a_user_blocks_sign_in_and_their_existing_token_at_once()
    {
        var customer = await factory.RegisterTenantAsync();
        var admin = await AdminAsync();
        var id = customer.Auth.User.Id;
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/applications")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{id}/disable", new ReasonRequest("Abuse report"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await customer.Client.GetAsync("/api/applications")).StatusCode); // same token, no waiting for expiry
        var (login, _) = await factory.LoginRawAsync(customer.Email, ApiFactory.Password);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal("account_disabled", await CodeOf(login));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PostAsync($"/api/admin/users/{id}/enable", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.LoginRawAsync(customer.Email, ApiFactory.Password)).Response.StatusCode);

        // a super admin cannot be disabled through the API
        var adminId = admin.Auth.User.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{adminId}/disable", new ReasonRequest("oops oops"))).StatusCode);
    }

    [Fact]
    public async Task Impersonation_is_read_only_audited_and_never_reaches_the_admin_api()
    {
        var customer = await factory.RegisterTenantAsync();
        await customer.CreateAppAsync("CustomerApp");
        var admin = await AdminAsync();
        var path = $"/api/admin/users/{customer.Auth.User.Id}/impersonate";

        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.PostAsJsonAsync(path, new ImpersonateRequest(null, "I am curious about this"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync(path, new ImpersonateRequest(null, "short"))).StatusCode); // a real reason is required
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Client.PostAsJsonAsync($"/api/admin/users/{admin.Auth.User.Id}/impersonate", new ImpersonateRequest(null, "impersonate myself please"))).StatusCode);

        var res = await admin.Client.PostAsJsonAsync(path, new ImpersonateRequest(null, "Ticket 4711: customer cannot see dashboards"));
        res.EnsureSuccessStatusCode();
        var session = (await res.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        Assert.Equal(ApiFactory.AdminEmail, session.User.ImpersonatedBy);
        Assert.False(res.Headers.Contains("Set-Cookie")); // no refresh token: it cannot outlive its short expiry

        var support = factory.CreateClient();
        support.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        var apps = (await support.GetFromJsonAsync<List<ApplicationDto>>("/api/applications", ApiFactory.Json))!;
        Assert.Equal("CustomerApp", Assert.Single(apps).Name);
        Assert.Equal(ApiFactory.AdminEmail, (await support.GetFromJsonAsync<UserDto>("/api/auth/me", ApiFactory.Json))!.ImpersonatedBy);

        var write = await support.PostAsJsonAsync("/api/applications", new CreateApplicationRequest("Sneaky", null, AppEnvironment.Production, null, null));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("impersonation_read_only", await CodeOf(write));
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = ApiFactory.Password, newPassword = "Another-pass-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/admin/overview")).StatusCode); // the support token has no admin rights

        // the customer can see that support looked, and so can the platform audit
        var orgAudit = (await customer.Client.GetFromJsonAsync<AuditPageDto>("/api/audit-logs?action=support.", ApiFactory.Json))!;
        var entry = Assert.Single(orgAudit.Items);
        Assert.Equal(ApiFactory.AdminEmail, entry.ActorEmail);
        Assert.Contains("Ticket 4711", entry.Detail);
        var platform = (await admin.Client.GetFromJsonAsync<PlatformAuditPageDto>("/api/admin/audit?action=user.impersonated", ApiFactory.Json))!;
        Assert.Contains(platform.Items, e => e.TargetId == customer.Auth.User.Id.ToString());
    }

    [Fact]
    public async Task Limits_set_by_the_super_admin_are_enforced()
    {
        var customer = await factory.RegisterTenantAsync();
        var admin = await AdminAsync();
        var set = await admin.Client.PutAsJsonAsync($"/api/admin/organizations/{customer.OrgId}/limits", new OrgLimitsRequest(1, 1, 5), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);

        await customer.CreateAppAsync("One");
        Assert.Equal(HttpStatusCode.Conflict, (await customer.Client.PostAsJsonAsync("/api/applications", new CreateApplicationRequest("Two", null, AppEnvironment.Production, null, null))).StatusCode);
        // the owner already fills the only seat
        Assert.Equal(HttpStatusCode.Conflict, (await customer.Client.PostAsJsonAsync("/api/invitations", new CreateInvitationRequest("new@example.com", OrgRole.Viewer), ApiFactory.Json)).StatusCode);
        // retention may not be chosen above the ceiling
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Client.PutAsJsonAsync("/api/organization/log-retention", new LogRetentionRequest(10), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.PutAsJsonAsync("/api/organization/log-retention", new LogRetentionRequest(5), ApiFactory.Json)).StatusCode);

        // clearing the limits lifts them
        await admin.Client.PutAsJsonAsync($"/api/admin/organizations/{customer.OrgId}/limits", new OrgLimitsRequest(null, null, null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, (await customer.Client.PostAsJsonAsync("/api/applications", new CreateApplicationRequest("Two", null, AppEnvironment.Production, null, null))).StatusCode);
    }

    [Fact]
    public async Task Platform_views_cover_every_organization_and_announcements_reach_customers()
    {
        var a = await factory.RegisterTenantAsync("Alpha Org");
        var b = await factory.RegisterTenantAsync("Beta Org");
        var anon = factory.CreateClient();
        foreach (var t in new[] { a, b })
            Assert.Equal(HttpStatusCode.Accepted, (await IngestAsync(anon, (await t.CreateKeyAsync((await t.CreateAppAsync()).Id)).Secret)).StatusCode);
        var admin = await AdminAsync();

        var orgs = (await admin.Client.GetFromJsonAsync<PagedResult<AdminOrgDto>>("/api/admin/organizations?pageSize=100", ApiFactory.Json))!;
        Assert.Contains(orgs.Items, o => o.Id == a.OrgId && o.OwnerEmail == a.Email);
        Assert.Contains(orgs.Items, o => o.Id == b.OrgId);
        Assert.Contains(orgs.Items, o => o.IsPlatform); // the operator's own organization is labelled, not hidden
        var found = (await admin.Client.GetFromJsonAsync<PagedResult<AdminUserDto>>($"/api/admin/users?search={a.Email}", ApiFactory.Json))!;
        Assert.Equal(a.Email, Assert.Single(found.Items).Email);

        var detail = (await admin.Client.GetFromJsonAsync<AdminOrgDetailDto>($"/api/admin/organizations/{a.OrgId}", ApiFactory.Json))!;
        Assert.Equal(1, detail.Usage24h.Logs);

        var usage = (await admin.Client.GetFromJsonAsync<AdminUsageReportDto>("/api/admin/usage", ApiFactory.Json))!;
        Assert.Contains(usage.Organizations, r => r.OrganizationId == a.OrgId && r.Logs == 1);
        Assert.Contains(usage.Organizations, r => r.OrganizationId == b.OrgId && r.Logs == 1);
        Assert.NotEmpty(usage.Storage);
        var overview = (await admin.Client.GetFromJsonAsync<AdminOverviewDto>("/api/admin/overview", ApiFactory.Json))!;
        Assert.True(overview.Customers >= 2);
        Assert.True(overview.Ingestion24h.Logs >= 2);
        var system = (await admin.Client.GetFromJsonAsync<AdminSystemDto>("/api/admin/system", ApiFactory.Json))!;
        Assert.Contains(system.Components, c => c.Name == "Database" && c.Status == "ok");

        // announcements: visible to customers while active, gone once archived
        var created = await admin.Client.PostAsJsonAsync("/api/admin/announcements", new CreateAnnouncementRequest("Planned downtime", "Saturday 02:00 UTC", AnnouncementSeverity.Warning, null, null), ApiFactory.Json);
        var id = (await created.Content.ReadFromJsonAsync<AnnouncementDto>(ApiFactory.Json))!.Id;
        Assert.Contains((await a.Client.GetFromJsonAsync<List<AnnouncementDto>>("/api/announcements", ApiFactory.Json))!, x => x.Id == id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync($"/api/admin/announcements/{id}")).StatusCode);
        Assert.DoesNotContain((await a.Client.GetFromJsonAsync<List<AnnouncementDto>>("/api/announcements", ApiFactory.Json))!, x => x.Id == id);
    }
}

public sealed class MaintenanceTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Maintenance_mode_stops_customers_and_ingestion_but_not_sign_in_or_the_super_admin()
    {
        var customer = await factory.RegisterTenantAsync();
        var key = await customer.CreateKeyAsync((await customer.CreateAppAsync()).Id);
        var admin = (await factory.LoginAsync(ApiFactory.AdminEmail)).Tenant;
        var anon = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.PutAsJsonAsync("/api/admin/maintenance", new MaintenanceRequest(true, "Back at 14:00"), ApiFactory.Json)).StatusCode);
        try
        {
            var blocked = await customer.Client.GetAsync("/api/applications");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
            Assert.Contains("Back at 14:00", await blocked.Content.ReadAsStringAsync());
            var ingest = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs = new[] { new { message = "x" } } }) };
            ingest.Headers.Add("X-API-Key", key.Secret);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await anon.SendAsync(ingest)).StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await factory.LoginRawAsync(customer.Email, ApiFactory.Password)).Response.StatusCode); // sign-in still works
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/api/applications")).StatusCode); // super admin is exempt
        }
        finally
        {
            await admin.Client.PutAsJsonAsync("/api/admin/maintenance", new MaintenanceRequest(false, null), ApiFactory.Json);
        }
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/applications")).StatusCode);
    }
}

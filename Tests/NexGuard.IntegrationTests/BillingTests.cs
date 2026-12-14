using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NexGuard.API.Contracts;
using NexGuard.API.Controllers;
using NexGuard.Domain;
using Xunit;

namespace NexGuard.IntegrationTests;

/// <summary>Plans: only organizations with a valid plan can use the product; the free trial is once per sign-up; limits follow the plan.</summary>
public sealed class BillingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<Tenant> AdminAsync() => (await factory.LoginAsync(ApiFactory.AdminEmail)).Tenant;

    private static async Task<string?> CodeOf(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    private static Task<HttpResponseMessage> SetPlanAsync(Tenant admin, Guid orgId, PlanTier plan, int? days = null, DateTime? endsAt = null) =>
        admin.Client.PutAsJsonAsync($"/api/admin/organizations/{orgId}/plan", new SetPlanRequest(plan, days, endsAt, null), ApiFactory.Json);

    private static async Task<HttpResponseMessage> IngestAsync(HttpClient anon, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs = new[] { new { message = "hello" } } }) };
        req.Headers.Add("X-API-Key", key);
        return await anon.SendAsync(req);
    }

    [Fact]
    public async Task A_new_sign_up_gets_a_trial_and_an_ended_plan_locks_the_organization_until_one_is_assigned()
    {
        var customer = await factory.RegisterTenantAsync();
        var key = await customer.CreateKeyAsync((await customer.CreateAppAsync()).Id);
        var admin = await AdminAsync();
        var anon = factory.CreateClient();

        var billing = (await customer.Client.GetFromJsonAsync<BillingDto>("/api/billing", ApiFactory.Json))!;
        Assert.Equal(PlanTier.Trial, billing.Plan);
        Assert.Equal(PlanStatus.Trial, billing.Status);
        Assert.InRange(billing.DaysLeft!.Value, 13, 14);
        Assert.Equal(HttpStatusCode.Accepted, (await IngestAsync(anon, key.Secret)).StatusCode);

        // customers cannot give themselves a plan
        Assert.Equal(HttpStatusCode.Forbidden, (await SetPlanAsync(customer, customer.OrgId, PlanTier.Business, days: 365)).StatusCode);

        // the trial ends
        Assert.Equal(HttpStatusCode.NoContent, (await SetPlanAsync(admin, customer.OrgId, PlanTier.Trial, endsAt: DateTime.UtcNow.AddMinutes(-1))).StatusCode);
        var locked = await customer.Client.GetAsync("/api/applications");
        Assert.Equal(HttpStatusCode.PaymentRequired, locked.StatusCode);
        Assert.Equal("plan_required", await CodeOf(locked));
        Assert.Equal(HttpStatusCode.Unauthorized, (await IngestAsync(anon, key.Secret)).StatusCode);
        // but they can still see why, and sign out / switch
        var expired = (await customer.Client.GetFromJsonAsync<BillingDto>("/api/billing", ApiFactory.Json))!;
        Assert.Equal(PlanStatus.Expired, expired.Status);
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/auth/me")).StatusCode);

        // a sale: the super admin assigns a plan, same token works again, ingestion resumes
        Assert.Equal(HttpStatusCode.NoContent, (await SetPlanAsync(admin, customer.OrgId, PlanTier.Team, days: 30)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await IngestAsync(anon, key.Secret)).StatusCode);

        var audit = (await admin.Client.GetFromJsonAsync<PlatformAuditPageDto>($"/api/admin/audit?organizationId={customer.OrgId}", ApiFactory.Json))!;
        Assert.Contains(audit.Items, e => e.Action == "org.plan_changed" && e.Detail!.Contains("Team"));
    }

    [Fact]
    public async Task Limits_follow_the_plan()
    {
        var customer = await factory.RegisterTenantAsync();
        var admin = await AdminAsync();
        var trialApps = (await customer.Client.GetFromJsonAsync<BillingDto>("/api/billing", ApiFactory.Json))!.Limits.Applications!.Value;

        for (var i = 0; i < trialApps; i++) await customer.CreateAppAsync($"app{i}");
        var over = await customer.Client.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("one-too-many", null, AppEnvironment.Production, null, null), ApiFactory.Json);
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await SetPlanAsync(admin, customer.OrgId, PlanTier.Team, days: 30)).StatusCode);
        await customer.CreateAppAsync("now-it-fits");

        // the Internal plan belongs to the operator's own organization only
        Assert.Equal(HttpStatusCode.BadRequest, (await SetPlanAsync(admin, customer.OrgId, PlanTier.Internal)).StatusCode);
    }

    [Fact]
    public async Task A_second_organization_does_not_get_another_free_trial()
    {
        var customer = await factory.RegisterTenantAsync();
        var created = await customer.Client.PostAsJsonAsync("/api/organizations", new OrganizationNameRequest("Second"));
        created.EnsureSuccessStatusCode();
        var second = (await created.Content.ReadFromJsonAsync<OrganizationSummaryDto>(ApiFactory.Json))!;

        var switched = await customer.Client.PostAsJsonAsync("/api/auth/switch-organization", new SwitchOrganizationRequest(second.Id));
        switched.EnsureSuccessStatusCode();
        var auth = (await switched.Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);

        Assert.Equal(HttpStatusCode.PaymentRequired, (await client.GetAsync("/api/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/billing")).StatusCode);
    }
}

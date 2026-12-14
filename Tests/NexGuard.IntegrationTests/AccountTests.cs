using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.Domain;
using NexGuard.Infrastructure;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class AccountTests(ApiFactory f) : IClassFixture<ApiFactory>
{
    private const string NewPassword = "An0ther!Passw0rd";

    private static Task<HttpResponseMessage> Post<T>(HttpClient c, string url, T body) => c.PostAsJsonAsync(url, body, ApiFactory.Json);

    private async Task<int> OutboxCountAsync(string email)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailMessages.CountAsync(m => m.ToAddress == email);
    }

    // ---------------------------------------------------------------- password recovery

    [Fact]
    public async Task A_password_reset_link_works_once_and_ends_every_existing_session()
    {
        var owner = await f.RegisterTenantAsync();
        var (_, oldCookie) = await f.LoginAsync(owner.Email);
        var anon = f.CreateClient();

        // Unknown address: same answer, nothing sent (cannot be used to find out who has an account).
        var ghost = $"nobody{Guid.NewGuid():N}@example.com";
        Assert.Equal(HttpStatusCode.Accepted, (await Post(anon, "/api/auth/forgot-password", new ForgotPasswordRequest(ghost))).StatusCode);
        Assert.Equal(0, await OutboxCountAsync(ghost));

        var before = await OutboxCountAsync(owner.Email);
        Assert.Equal(HttpStatusCode.Accepted, (await Post(anon, "/api/auth/forgot-password", new ForgotPasswordRequest(owner.Email))).StatusCode);
        Assert.Equal(before + 1, await OutboxCountAsync(owner.Email));
        var token = await f.VerificationTokenAsync(owner.Email);

        Assert.Equal(HttpStatusCode.BadRequest, (await Post(anon, "/api/auth/reset-password", new ResetPasswordRequest("guess", NewPassword))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(anon, "/api/auth/reset-password", new ResetPasswordRequest(token, NewPassword))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(anon, "/api/auth/reset-password", new ResetPasswordRequest(token, "Third!Passw0rd"))).StatusCode); // single use

        Assert.Equal(HttpStatusCode.Unauthorized, (await f.RefreshAsync(oldCookie)).StatusCode); // old session is dead
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.LoginRawAsync(owner.Email, NewPassword)).Response.StatusCode);
    }

    // ---------------------------------------------------------------- MFA

    private static async Task<(string Secret, List<string> Recovery)> EnableMfaAsync(Tenant t)
    {
        var setup = (await (await Post(t.Client, "/api/auth/mfa/setup", new { })).Content.ReadFromJsonAsync<MfaSetupResponse>(ApiFactory.Json))!;
        var code = Totp.CodeFor(setup.Secret, Totp.StepAt(DateTime.UtcNow));
        var enable = await Post(t.Client, "/api/auth/mfa/enable", new MfaEnableRequest(code));
        enable.EnsureSuccessStatusCode();
        return (setup.Secret, (await enable.Content.ReadFromJsonAsync<MfaEnableResponse>(ApiFactory.Json))!.RecoveryCodes.ToList());
    }

    private static string NextCode(string secret, int stepsAhead = 1) => Totp.CodeFor(secret, Totp.StepAt(DateTime.UtcNow) + stepsAhead);

    [Fact]
    public async Task Sign_in_needs_a_fresh_authenticator_code_or_an_unused_recovery_code()
    {
        var owner = await f.RegisterTenantAsync();
        var (secret, recovery) = await EnableMfaAsync(owner);

        // Password alone is no longer enough, and a wrong code is refused.
        var noCode = await f.LoginRawAsync(owner.Email, ApiFactory.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, noCode.Response.StatusCode);
        Assert.Contains("mfa_required", await noCode.Response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, "000000")).Response.StatusCode);

        // A code works once: replaying it (even inside its validity window) is refused.
        var code = NextCode(secret);
        Assert.Equal(HttpStatusCode.OK, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, code)).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, code)).Response.StatusCode);

        // A recovery code works once.
        Assert.Equal(HttpStatusCode.OK, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, recovery[0])).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, recovery[0])).Response.StatusCode);

        // A stolen session cannot switch MFA off without the password and a code.
        var (signedIn, _) = await f.LoginAsync(owner.Email, ApiFactory.Password, recovery[1]);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(signedIn.Client, "/api/auth/mfa/disable", new MfaDisableRequest("wrong-password", recovery[2]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(signedIn.Client, "/api/auth/mfa/disable", new MfaDisableRequest(ApiFactory.Password, "000000"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password)).Response.StatusCode);
    }

    [Fact]
    public async Task Repeated_wrong_codes_lock_MFA_even_for_the_right_code()
    {
        var owner = await f.RegisterTenantAsync();
        var (secret, _) = await EnableMfaAsync(owner);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.LoginRawAsync(owner.Email, ApiFactory.Password, "000000")).Response.StatusCode);

        var locked = await f.LoginRawAsync(owner.Email, ApiFactory.Password, NextCode(secret));
        Assert.Equal(HttpStatusCode.Unauthorized, locked.Response.StatusCode);
        Assert.Contains("mfa_locked", await locked.Response.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- sessions

    [Fact]
    public async Task A_user_can_end_their_other_sessions_but_never_someone_elses()
    {
        var owner = await f.RegisterTenantAsync();
        var (a, cookieA) = await f.LoginAsync(owner.Email);
        var (_, cookieB) = await f.LoginAsync(owner.Email);
        var stranger = await f.RegisterTenantAsync();

        Task<List<SessionDto>> List() => a.Client.GetFromJsonAsync<List<SessionDto>>("/api/auth/sessions", ApiFactory.Json)!;
        var sessions = await List();
        Assert.True(sessions.Count >= 2);
        var current = Assert.Single(sessions, s => s.IsCurrent);

        // Another user naming this session id gets "not found" and changes nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.DeleteAsync($"/api/auth/sessions/{current.Id}")).StatusCode);
        Assert.Contains(await List(), s => s.Id == current.Id);

        var revoke = await a.Client.PostAsync("/api/auth/sessions/revoke-others", null);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.RefreshAsync(cookieB)).StatusCode);
        Assert.Single(await List());
    }

    // ---------------------------------------------------------------- invitations & roles

    [Fact]
    public async Task An_invitation_grants_exactly_the_invited_role_once_and_only_to_the_invited_address()
    {
        var owner = await f.RegisterTenantAsync("Acme");
        var admin = await owner.JoinAsync(f, OrgRole.Administrator);
        var viewer = await owner.JoinAsync(f, OrgRole.Viewer);
        Assert.Equal(OrgRole.Administrator, admin.Auth.User.Role);
        Assert.Equal(owner.OrgId, admin.OrgId);

        // Who may invite whom.
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(viewer.Client, "/api/invitations", new CreateInvitationRequest("x@example.com", OrgRole.Viewer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(admin.Client, "/api/invitations", new CreateInvitationRequest("x@example.com", OrgRole.Owner))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(owner.Client, "/api/invitations", new CreateInvitationRequest(viewer.Email, OrgRole.Viewer))).StatusCode); // already a member

        // An invitation for an existing account is accepted only by that account, and only once.
        var other = await f.RegisterTenantAsync("Other");
        var invite = await Post(owner.Client, "/api/invitations", new CreateInvitationRequest(other.Email, OrgRole.Developer));
        invite.EnsureSuccessStatusCode();
        var token = await f.VerificationTokenAsync(other.Email);
        var wrongPerson = await f.RegisterTenantAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(wrongPerson.Client, "/api/invitations/accept", new AcceptInvitationRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(other.Client, "/api/invitations/accept", new AcceptInvitationRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(other.Client, "/api/invitations/accept", new AcceptInvitationRequest(token))).StatusCode);

        var members = (await owner.Client.GetFromJsonAsync<List<MemberDto>>("/api/members", ApiFactory.Json))!;
        Assert.Equal(OrgRole.Developer, members.Single(m => m.Email == other.Email).Role);

        // Another organization cannot see or cancel Acme's invitations.
        var pending = (await Post(owner.Client, "/api/invitations", new CreateInvitationRequest($"p{Guid.NewGuid():N}@example.com", OrgRole.Viewer))).Content;
        var pendingId = (await pending.ReadFromJsonAsync<InvitationDto>(ApiFactory.Json))!.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await wrongPerson.Client.DeleteAsync($"/api/invitations/{pendingId}")).StatusCode);
    }

    [Fact]
    public async Task Role_changes_follow_the_hierarchy_keep_one_owner_and_cut_off_removed_members()
    {
        var owner = await f.RegisterTenantAsync();
        var admin = await owner.JoinAsync(f, OrgRole.Administrator);
        var dev = await owner.JoinAsync(f, OrgRole.Developer);
        var (_, devCookie) = await f.LoginAsync(dev.Email);
        var outsider = await f.RegisterTenantAsync();

        Task<HttpResponseMessage> SetRole(Tenant actor, Guid userId, OrgRole role) =>
            actor.Client.PutAsJsonAsync($"/api/members/{userId}/role", new ChangeRoleRequest(role), ApiFactory.Json);

        // A developer cannot manage anyone; an administrator cannot touch the owner or mint owners.
        Assert.Equal(HttpStatusCode.Forbidden, (await SetRole(dev, admin.Auth.User.Id, OrgRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetRole(admin, owner.Auth.User.Id, OrgRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetRole(admin, dev.Auth.User.Id, OrgRole.Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Client.DeleteAsync($"/api/members/{owner.Auth.User.Id}")).StatusCode);

        // Another organization cannot reach these members at all.
        Assert.Equal(HttpStatusCode.NotFound, (await SetRole(outsider, dev.Auth.User.Id, OrgRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.DeleteAsync($"/api/members/{dev.Auth.User.Id}")).StatusCode);

        // Nobody changes their own role, and the last owner can neither leave nor be demoted.
        Assert.Equal(HttpStatusCode.BadRequest, (await SetRole(owner, owner.Auth.User.Id, OrgRole.Administrator)).StatusCode); // not your own role
        Assert.Equal(HttpStatusCode.NoContent, (await SetRole(owner, admin.Auth.User.Id, OrgRole.Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SetRole(admin, owner.Auth.User.Id, OrgRole.Administrator)).StatusCode); // now allowed: admin is an owner
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Client.DeleteAsync($"/api/members/{admin.Auth.User.Id}")).StatusCode); // last owner cannot leave

        // Removing a member ends their sessions in this organization.
        Assert.Equal(HttpStatusCode.OK, (await f.RefreshAsync(devCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync($"/api/members/{dev.Auth.User.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.RefreshAsync(devCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await dev.Client.GetAsync("/api/applications")).StatusCode); // their still-valid access token stops working at once
    }

    // ---------------------------------------------------------------- audit log

    [Fact]
    public async Task The_audit_log_records_admin_actions_for_that_organization_only_and_only_admins_can_read_it()
    {
        var owner = await f.RegisterTenantAsync("Audited");
        var dev = await owner.JoinAsync(f, OrgRole.Developer);
        var other = await f.RegisterTenantAsync("Elsewhere");
        (await owner.Client.PutAsJsonAsync($"/api/members/{dev.Auth.User.Id}/role", new ChangeRoleRequest(OrgRole.Viewer), ApiFactory.Json)).EnsureSuccessStatusCode();
        await other.CreateAppAsync("only-in-other-org");

        var page = (await owner.Client.GetFromJsonAsync<AuditPageDto>("/api/audit-logs?action=member.", ApiFactory.Json))!;
        Assert.Contains(page.Items, e => e.Action == AuditActions.MemberRoleChanged && e.ActorEmail == owner.Email && e.Detail!.Contains("Developer → Viewer"));
        Assert.Contains(page.Items, e => e.Action == AuditActions.MemberInvited);

        var all = (await owner.Client.GetFromJsonAsync<AuditPageDto>("/api/audit-logs", ApiFactory.Json))!;
        Assert.DoesNotContain(all.Items, e => e.Action == AuditActions.ApplicationCreated && e.Detail!.Contains("only-in-other-org"));

        Assert.Equal(HttpStatusCode.Forbidden, (await dev.Client.GetAsync("/api/audit-logs")).StatusCode);
    }
}

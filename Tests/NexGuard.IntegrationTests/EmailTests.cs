using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.API.Contracts;
using NexGuard.API.Email;
using NexGuard.Domain;
using NexGuard.Infrastructure;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class EmailTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient NewClient() => factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private async Task<T> InDbAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = factory.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    [Fact]
    public async Task A_new_account_cannot_sign_in_until_it_follows_the_emailed_link()
    {
        var c = NewClient();
        var email = $"v{Guid.NewGuid():N}@example.com";
        var reg = await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, ApiFactory.Password, "V", "Org"));
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        Assert.Null(reg.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.FirstOrDefault(h => h.StartsWith("nxm_rt=")) : null); // no session yet

        var blocked = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ApiFactory.Password));
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Contains("email_not_verified", await blocked.Content.ReadAsStringAsync());

        // A guessed token does nothing; the real one works, and opening the link twice is harmless.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest("not-a-real-token"))).StatusCode);
        var token = await factory.VerificationTokenAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(token))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ApiFactory.Password))).StatusCode);
    }

    [Fact]
    public async Task An_expired_verification_link_is_rejected_and_the_account_stays_locked()
    {
        var c = NewClient();
        var email = $"x{Guid.NewGuid():N}@example.com";
        (await c.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, ApiFactory.Password, "X", "Org"))).EnsureSuccessStatusCode();
        var token = await factory.VerificationTokenAsync(email);
        await InDbAsync(async db =>
        {
            await db.EmailVerificationTokens.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
            return 0;
        });

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(token))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ApiFactory.Password))).StatusCode);
    }

    private sealed class FakeTransport : IEmailTransport
    {
        public bool IsConfigured { get; set; }
        public List<string> Sent { get; } = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct) { Sent.Add(message.ToAddress); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Queued_email_waits_while_SMTP_is_unconfigured_and_is_sent_once_it_is()
    {
        var transport = new FakeTransport();
        using var f = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IEmailTransport>(transport)));
        var email = $"q{Guid.NewGuid():N}@example.com";
        (await f.CreateClient().PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, ApiFactory.Password, "Q", "Org"))).EnsureSuccessStatusCode();

        async Task<int> Cycle()
        {
            using var scope = f.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<EmailProcessor>().RunCycleAsync(CancellationToken.None);
        }
        Task<EmailMessage> Mine() => InDbAsync(db => db.EmailMessages.AsNoTracking().SingleAsync(m => m.ToAddress == email));

        // No credentials yet: nothing is sent, nothing is lost, no attempt is burned.
        Assert.Equal(0, await Cycle());
        var waiting = await Mine();
        Assert.Equal(EmailStatus.Pending, waiting.Status);
        Assert.Equal(0, waiting.Attempts);
        Assert.Contains("token=", waiting.TextBody);

        // Credentials added: it goes out, and the one-time link is no longer kept.
        transport.IsConfigured = true;
        Assert.True(await Cycle() >= 1);
        Assert.Contains(email, transport.Sent);
        var sent = await Mine();
        Assert.Equal(EmailStatus.Sent, sent.Status);
        Assert.Equal("", sent.TextBody);
        Assert.Equal("", sent.HtmlBody);
    }
}

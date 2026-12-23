using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using dSecure.API;
using dSecure.API.Accounts;
using dSecure.API.Admin;
using dSecure.API.Alerting;
using dSecure.API.Email;
using dSecure.API.Monitoring;
using dSecure.API.Vulnerabilities;
using dSecure.API.Ai;
using dSecure.API.Reports;
using dSecure.API.Retention;
using dSecure.API.Security;
using dSecure.API.SecurityMonitoring;
using dSecure.Domain;
using dSecure.Infrastructure;

// Development: credentials come from the git-ignored .env file (see DevEnvironment).
if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), Environments.Development, StringComparison.OrdinalIgnoreCase))
    DevEnvironment.Load(Directory.GetCurrentDirectory());

var builder = WebApplication.CreateBuilder(args);

// ---------- Configuration ----------
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.Section));
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwt.Key) || jwt.Key.Length < 32)
    throw new InvalidOperationException("Jwt:Key must be set (environment variable Jwt__Key) to a random value of at least 32 characters.");

// Links in emails (verification, password reset, invitations) come from configuration only, never from the request.
builder.Services.Configure<AppOptions>(builder.Configuration.GetSection(AppOptions.Section));
if (!(Uri.TryCreate(builder.Configuration[$"{AppOptions.Section}:PublicUrl"], UriKind.Absolute, out var publicUrl)
      && publicUrl.Scheme is "http" or "https"))
    throw new InvalidOperationException("App:PublicUrl (environment variable App__PublicUrl) must be the absolute http(s) URL of the web UI, e.g. https://dsecure.example.com, because emails (verification, password reset, invitations) link to it.");

// ---------- Services ----------
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<TokenService>();

// ---------- Accounts: sessions, MFA, audit log ----------
builder.Services.Configure<AccountOptions>(builder.Configuration.GetSection(AccountOptions.Section));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<MfaService>();
builder.Services.AddScoped<IAuditLog, AuditLog>();

// ---------- Alerting ----------
builder.Services.Configure<AlertOptions>(builder.Configuration.GetSection(AlertOptions.Section));
var alertOptions = builder.Configuration.GetSection(AlertOptions.Section).Get<AlertOptions>() ?? new AlertOptions();
builder.Services.AddHttpClient(WebhookSender.ClientName, c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => OutboundPolicy.CreateHandler(alertOptions.AllowPrivateWebhookTargets));
builder.Services.AddSingleton<WebhookSender>();
builder.Services.AddScoped<AlertEvaluator>();
builder.Services.AddHostedService<AlertWorker>();

// ---------- Uptime monitoring ----------
builder.Services.Configure<MonitoringOptions>(builder.Configuration.GetSection(MonitoringOptions.Section));
builder.Services.AddScoped<MonitorRunner>();
builder.Services.AddHostedService<MonitorWorker>();

// ---------- Vulnerability management ----------
builder.Services.Configure<VulnerabilityOptions>(builder.Configuration.GetSection(VulnerabilityOptions.Section));
builder.Services.AddHttpClient(DependencyScanner.ClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<DependencyScanner>();
builder.Services.AddHostedService<VulnerabilityWorker>();

// ---------- Reports and assistant ----------
builder.Services.AddScoped<ReportBuilder>();
builder.Services.AddScoped<ReportProcessor>();
builder.Services.AddHostedService<ReportWorker>();
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.Section));
builder.Services.AddScoped<ContextBuilder>();
builder.Services.AddSingleton<IAssistantModel, ClaudeAssistantModel>();

// ---------- Security monitoring ----------
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.Section));
builder.Services.AddScoped<SecurityDetector>();
builder.Services.AddHttpClient(ThreatFeeds.ClientName, c => { c.Timeout = TimeSpan.FromSeconds(30); c.MaxResponseContentBufferSize = 5_000_000; })
    .ConfigurePrimaryHttpMessageHandler(() => OutboundPolicy.CreateHandler(false));
builder.Services.AddHostedService<ThreatFeeds>();

// ---------- Platform administration ----------
builder.Services.Configure<SuperAdminOptions>(builder.Configuration.GetSection(SuperAdminOptions.Section));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PlatformSettingsCache>();
builder.Services.AddSingleton<WorkerStatusRegistry>();
builder.Services.AddScoped<IPlatformAudit, PlatformAudit>();

// ---------- Billing / plans ----------
builder.Services.Configure<dSecure.API.Billing.BillingOptions>(builder.Configuration.GetSection(dSecure.API.Billing.BillingOptions.Section));

// ---------- Retention ----------
builder.Services.Configure<RetentionOptions>(builder.Configuration.GetSection(RetentionOptions.Section));
builder.Services.AddScoped<RetentionProcessor>();
builder.Services.Configure<dSecure.API.Logs.LogOptions>(builder.Configuration.GetSection(dSecure.API.Logs.LogOptions.Section));
builder.Services.AddHostedService<RetentionWorker>();

// ---------- Email (reusable: inject IEmailService and call Enqueue) ----------
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.Section));
builder.Services.AddSingleton<IEmailTransport, SmtpEmailTransport>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<EmailProcessor>();
builder.Services.AddHostedService<EmailWorker>();

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddRequestDecompression(); // OTLP exporters commonly gzip their payloads
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("postgres");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.SigningKey(jwt),
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = Claims.UserId,
            RoleClaimType = Claims.Role,
        };
        // The role in the token is only a hint. On every request the current membership decides, so removing a member or
        // changing a role takes effect immediately instead of when their 15-minute access token expires.
        o.Events = new JwtBearerEvents
        {
            OnTokenValidated = TokenRevalidation.ValidateAsync,
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthHandler>(ApiKeys.Scheme, null);

builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Policies.CanWrite, p => p.RequireAuthenticatedUser()
        .RequireRole(nameof(OrgRole.Owner), nameof(OrgRole.Administrator), nameof(OrgRole.Developer)))
    .AddPolicy(Policies.CanAdminister, p => p.RequireAuthenticatedUser()
        .RequireRole(nameof(OrgRole.Owner), nameof(OrgRole.Administrator)))
    .AddPolicy(Policies.SuperAdmin, p => p.RequireAuthenticatedUser().AddRequirements(new SuperAdminRequirement()));
builder.Services.AddSingleton<IAuthorizationHandler, SuperAdminHandler>();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Brute-force protection for login/register/refresh, per client IP.
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimit:AuthPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    // Assistant questions cost money: per user.
    o.AddPolicy("ai", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(Claims.UserId)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimit:AiPerMinute", 6), Window = TimeSpan.FromMinutes(1) }));
    // Per API key (hashed so the raw key is never held as a dictionary key).
    o.AddPolicy("ingest", ctx => RateLimitPartition.GetFixedWindowLimiter(
        TokenService.Sha256Hex(ctx.Request.Headers[ApiKeys.HeaderName].ToString() is { Length: > 0 } k ? k : ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimit:IngestPerMinute", 600), Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // The reverse proxy (nginx in Docker) is on a private network we do not enumerate; trust only when explicitly enabled.
    if (builder.Configuration.GetValue("Proxy:TrustForwardedHeaders", false)) { o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); }
});

var app = builder.Build();

// ---------- Pipeline ----------
app.UseForwardedHeaders();
app.UseRequestDecompression();
app.UseExceptionHandler(); // safe ProblemDetails responses, no stack traces
app.UseStatusCodePages();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

if (app.Environment.IsDevelopment()) app.MapOpenApi();
else if (app.Configuration.GetValue("Https:Redirect", false)) { app.UseHsts(); app.UseHttpsRedirection(); }

app.UseAuthentication();
app.UseMiddleware<PlatformGateMiddleware>();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
try { await SuperAdminSeeder.SeedAsync(app.Services); }
catch (Exception ex) { app.Logger.LogError(ex, "Seeding the super admin account failed; the API continues without it."); }

app.Run();

public partial class Program; // for WebApplicationFactory in integration tests

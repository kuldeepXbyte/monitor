using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using dSecure.Domain;

namespace dSecure.Infrastructure;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<User> Users => Set<User>();
    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<MfaRecoveryCode> MfaRecoveryCodes => Set<MfaRecoveryCode>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();
     public DbSet<PlatformAuditEntry> PlatformAudit => Set<PlatformAuditEntry>();
    public DbSet<PlatformSettings> PlatformSettings => Set<PlatformSettings>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();
    public DbSet<Application> Applications => Set<Application>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<LogEntry> Logs => Set<LogEntry>();
    public DbSet<SpanRecord> Spans => Set<SpanRecord>();
    public DbSet<MetricPoint> MetricPoints => Set<MetricPoint>();
    public DbSet<InfraHost> InfraHosts => Set<InfraHost>();
    public DbSet<InfraSample> InfraSamples => Set<InfraSample>();
    public DbSet<KubernetesCluster> KubernetesClusters => Set<KubernetesCluster>();
    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<ThreatIndicator> ThreatIndicators => Set<ThreatIndicator>();
    public DbSet<UptimeMonitor> Monitors => Set<UptimeMonitor>();
    public DbSet<VulnerabilityFinding> VulnerabilityFindings => Set<VulnerabilityFinding>();
    public DbSet<DependencyManifest> DependencyManifests => Set<DependencyManifest>();
    public DbSet<Dashboard> Dashboards => Set<Dashboard>();
    public DbSet<ReportSchedule> ReportSchedules => Set<ReportSchedule>();
    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();
    public DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<MonitorResult> MonitorResults => Set<MonitorResult>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<AlertEvent> AlertEvents => Set<AlertEvent>();
    public DbSet<Incident> Incidents => Set<Incident>();
    /// <summary>ASP.NET Data Protection key ring (protects notification-channel URLs at rest).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Organization>(e =>
        {
            e.ToTable("organizations");
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.SuspendedReason).HasMaxLength(500);
            e.Property(x => x.Plan).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<Dashboard>(e =>
        {
            e.ToTable("dashboards");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.WidgetsJson).HasColumnType("jsonb");
            e.HasIndex(x => x.OrganizationId);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ReportSchedule>(e =>
        {
            e.ToTable("report_schedules");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Recipients).HasMaxLength(2000);
            e.HasIndex(x => x.NextRunAt);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SupportTicket>(e =>
        {
            e.ToTable("support_tickets");
            e.Property(x => x.Subject).HasMaxLength(150).IsRequired();
            e.Property(x => x.CreatedByEmail).HasMaxLength(256);
            e.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.OrganizationId, x.UpdatedAt });
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TicketMessage>(e =>
        {
            e.ToTable("ticket_messages");
            e.Property(x => x.AuthorEmail).HasMaxLength(256);
            e.Property(x => x.Body).HasMaxLength(4000).IsRequired();
            e.HasIndex(x => x.TicketId);
            e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Invoice>(e =>
        {
            e.ToTable("invoices");
            e.Ignore(x => x.Total);
            e.Property(x => x.Number).HasMaxLength(40).IsRequired();
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.Amount).HasPrecision(14, 2);
            e.Property(x => x.TaxPercent).HasPrecision(5, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.OrganizationId);
            // Restrict: deleting a customer must not silently destroy financial records.
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<VulnerabilityFinding>(e =>
        {
            e.ToTable("vulnerability_findings");
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.SourceName).HasMaxLength(200);
            e.Property(x => x.Fingerprint).HasMaxLength(300).IsRequired();
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.Property(x => x.Remediation).HasMaxLength(500);
            e.HasIndex(x => new { x.OrganizationId, x.Source, x.SourceId, x.Fingerprint }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.Status });
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DependencyManifest>(e =>
        {
            e.ToTable("dependency_manifests");
            e.Property(x => x.FileName).HasMaxLength(200).IsRequired();
            e.Property(x => x.PackagesJson).HasColumnType("jsonb");
            e.Property(x => x.ScanError).HasMaxLength(300);
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.FileName }).IsUnique();
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Application>().WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UptimeMonitor>(e =>
        {
            e.ToTable("monitors");
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Target).HasMaxLength(500).IsRequired();
            e.Property(x => x.Keyword).HasMaxLength(200);
            e.Property(x => x.LastError).HasMaxLength(300);
            e.Property(x => x.CertIssuer).HasMaxLength(300);
            e.Property(x => x.DnsAnswer).HasMaxLength(1000);
            e.HasIndex(x => x.OrganizationId);
            e.HasIndex(x => x.NextCheckAt);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MonitorResult>(e =>
        {
            e.ToTable("monitor_results");
            e.Property(x => x.Error).HasMaxLength(300);
            e.HasIndex(x => new { x.MonitorId, x.Timestamp });
            e.HasIndex(x => new { x.OrganizationId, x.Timestamp });
            e.HasOne<UptimeMonitor>().WithMany().HasForeignKey(x => x.MonitorId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SecurityEvent>(e =>
        {
            e.ToTable("security_events");
            e.HasIndex(x => new { x.OrganizationId, x.Fingerprint }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.LastSeen }).IsDescending(false, true);
            e.Property(x => x.Category).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Evidence).HasMaxLength(700);
            e.Property(x => x.SourceIp).HasMaxLength(64);
            e.Property(x => x.Resource).HasMaxLength(200);
            e.Property(x => x.TraceId).HasMaxLength(64);
            e.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ThreatIndicator>(e =>
        {
            e.ToTable("threat_indicators");
            e.HasIndex(x => new { x.OrganizationId, x.Source });
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Value).HasMaxLength(200).IsRequired();
            e.Property(x => x.Source).HasMaxLength(100).IsRequired();
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PlatformAuditEntry>(e =>
        {
            e.ToTable("platform_audit_log");
            e.HasIndex(x => x.Id).IsDescending();
            e.HasIndex(x => new { x.TargetOrganizationId, x.Id }).IsDescending(false, true);
            e.Property(x => x.ActorEmail).HasMaxLength(254);
            e.Property(x => x.Action).HasMaxLength(60).IsRequired();
            e.Property(x => x.TargetType).HasMaxLength(40);
            e.Property(x => x.TargetId).HasMaxLength(64);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.Property(x => x.Ip).HasMaxLength(64);
        });

        b.Entity<PlatformSettings>(e =>
        {
            e.ToTable("platform_settings");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.MaintenanceMessage).HasMaxLength(500);
            e.Property(x => x.UpdatedBy).HasMaxLength(254);
            e.ToTable(t => t.HasCheckConstraint("ck_platform_settings_single_row", "\"Id\" = 1"));
            e.HasData(new PlatformSettings { Id = 1, UpdatedAt = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc) });
        });

        b.Entity<Announcement>(e =>
        {
            e.ToTable("announcements");
            e.Property(x => x.Title).HasMaxLength(150).IsRequired();
            e.Property(x => x.Body).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.CreatedBy).HasMaxLength(254);
            e.HasIndex(x => new { x.StartsAt, x.EndsAt });
        });

        b.Entity<User>(e =>
        {
            e.ToTable("users");
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.Email).HasMaxLength(254).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(120).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(200).IsRequired();
            e.Property(x => x.MfaSecretProtected).HasMaxLength(500);
        });

        b.Entity<OrganizationMember>(e =>
        {
            e.ToTable("organization_members");
            e.HasKey(x => new { x.OrganizationId, x.UserId });
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
            e.HasIndex(x => x.UserId);
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedByIp).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(300);
        });

        b.Entity<EmailVerificationToken>(e =>
        {
            e.ToTable("email_verification_tokens");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PasswordResetToken>(e =>
        {
            e.ToTable("password_reset_tokens");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MfaRecoveryCode>(e =>
        {
            e.ToTable("mfa_recovery_codes");
            e.HasIndex(x => new { x.UserId, x.CodeHash }).IsUnique();
            e.Property(x => x.CodeHash).HasMaxLength(64).IsRequired();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Invitation>(e =>
        {
            e.ToTable("invitations");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.Email });
            e.Property(x => x.Email).HasMaxLength(254).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("audit_log");
            e.HasIndex(x => new { x.OrganizationId, x.Id }).IsDescending(false, true);
            e.Property(x => x.ActorEmail).HasMaxLength(254);
            e.Property(x => x.Action).HasMaxLength(60).IsRequired();
            e.Property(x => x.TargetType).HasMaxLength(40);
            e.Property(x => x.TargetId).HasMaxLength(64);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EmailMessage>(e =>
        {
            e.ToTable("email_messages");
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.Property(x => x.ToAddress).HasMaxLength(254).IsRequired();
            e.Property(x => x.ToName).HasMaxLength(120);
            e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.LastError).HasMaxLength(500);
        });

        b.Entity<Application>(e =>
        {
            e.ToTable("applications");
            e.HasIndex(x => new { x.OrganizationId, x.Name, x.Environment }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Technology).HasMaxLength(60);
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.Environment).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId });
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Prefix).HasMaxLength(24).IsRequired();
            e.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
            e.HasOne(x => x.Application).WithMany(a => a.ApiKeys).HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<LogEntry>(e =>
        {
            e.ToTable("logs");
            e.Property(x => x.Level).HasConversion<int>();
            e.Property(x => x.Message).HasMaxLength(16_000).IsRequired();
            e.Property(x => x.Service).HasMaxLength(200);
            e.Property(x => x.Host).HasMaxLength(200);
            e.Property(x => x.Environment).HasMaxLength(40);
            e.Property(x => x.TraceId).HasMaxLength(64);
            e.Property(x => x.SpanId).HasMaxLength(32);
            e.Property(x => x.PropertiesJson).HasColumnType("jsonb");
            // Primary access paths: newest-first per org, and newest-first per app.
            e.HasIndex(x => new { x.OrganizationId, x.Timestamp }).IsDescending(false, true);
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.Timestamp }).IsDescending(false, false, true);
            e.HasIndex(x => new { x.OrganizationId, x.TraceId });
        });

        b.Entity<SpanRecord>(e =>
        {
            e.ToTable("spans");
            e.Property(x => x.TraceId).HasMaxLength(32).IsRequired();
            e.Property(x => x.SpanId).HasMaxLength(16).IsRequired();
            e.Property(x => x.ParentSpanId).HasMaxLength(16);
            e.Property(x => x.Name).HasMaxLength(500).IsRequired();
            e.Property(x => x.Service).HasMaxLength(200);
            e.Property(x => x.StatusMessage).HasMaxLength(2000);
            e.Property(x => x.AttributesJson).HasColumnType("jsonb");
            e.Property(x => x.EventsJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OrganizationId, x.TraceId });
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.StartTime }).IsDescending(false, false, true);
            e.HasIndex(x => new { x.OrganizationId, x.Service, x.StartTime }).IsDescending(false, false, true);
        });

        b.Entity<MetricPoint>(e =>
        {
            e.ToTable("metric_points");
            e.Property(x => x.Name).HasMaxLength(300).IsRequired();
            e.Property(x => x.Type).HasMaxLength(20).IsRequired();
            e.Property(x => x.Unit).HasMaxLength(50);
            e.Property(x => x.Service).HasMaxLength(200);
            e.Property(x => x.AttributesJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OrganizationId, x.Name, x.Timestamp });
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.Name, x.Timestamp });
        });

        b.Entity<InfraHost>(e =>
        {
            e.ToTable("infra_hosts");
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Platform).HasMaxLength(20).IsRequired();
            e.Property(x => x.OsDescription).HasMaxLength(300);
            e.Property(x => x.Architecture).HasMaxLength(30);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.Property(x => x.AgentVersion).HasMaxLength(40);
            e.Property(x => x.SnapshotJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.Name }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.LastSeenAt });
        });

        b.Entity<InfraSample>(e =>
        {
            e.ToTable("infra_samples");
            e.HasIndex(x => new { x.HostId, x.Timestamp });
            e.HasIndex(x => new { x.OrganizationId, x.Timestamp });
            e.HasIndex(x => x.Timestamp);
        });

        b.Entity<KubernetesCluster>(e =>
        {
            e.ToTable("kubernetes_clusters");
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Version).HasMaxLength(60);
            e.Property(x => x.SnapshotJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OrganizationId, x.ApplicationId, x.Name }).IsUnique();
        });

        b.Entity<NotificationChannel>(e =>
        {
            e.ToTable("notification_channels");
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ProtectedUrl).HasMaxLength(4000).IsRequired();
            e.Property(x => x.UrlHint).HasMaxLength(255).IsRequired();
            e.HasIndex(x => x.OrganizationId);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AlertRule>(e =>
        {
            e.ToTable("alert_rules");
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Signal).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Aggregation).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.MinLogLevel).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Comparison).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.MetricName).HasMaxLength(300);
            e.Property(x => x.SearchText).HasMaxLength(200);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.OrganizationId, x.Enabled });
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Application>().WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AlertEvent>(e =>
        {
            e.ToTable("alert_events");
            e.Property(x => x.RuleName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.DeliveryStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Message).HasMaxLength(1000).IsRequired();
            e.Property(x => x.DeliveryError).HasMaxLength(1000);
            e.HasIndex(x => new { x.OrganizationId, x.Timestamp }).IsDescending(false, true);
            e.HasIndex(x => x.DeliveryStatus); // the evaluator scans for Pending
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AlertRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Incident>(e =>
        {
            e.ToTable("incidents");
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.OrganizationId, x.Status, x.StartedAt }).IsDescending(false, false, true);
            e.HasIndex(x => x.RuleId);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AlertRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}

using Npgsql;

namespace NexGuard.API;

/// <summary>
/// Development only: loads the git-ignored <c>.env</c> file (searched upward from the content root) into process
/// environment variables, so credentials live in one place and never in committed config.
/// Real environment variables always win over <c>.env</c>. Plain <c>KEY=VALUE</c> lines; <c>#</c> comments; optional quotes.
/// </summary>
public static class DevEnvironment
{
    private const string ConnectionStringVar = "ConnectionStrings__Postgres";

    // .env name -> configuration key (environment-variable form). Only credentials/connection settings live in .env.
    private static readonly (string Env, string Config)[] ConfigMap =
    [
        ("JWT_KEY", "Jwt__Key"),
        ("SMTP_HOST", "Email__Smtp__Host"),
        ("SMTP_PORT", "Email__Smtp__Port"),
        ("SMTP_SECURITY", "Email__Smtp__Security"),
        ("SMTP_USERNAME", "Email__Smtp__Username"),
        ("SMTP_PASSWORD", "Email__Smtp__Password"),
        ("SMTP_FROM_ADDRESS", "Email__Smtp__FromAddress"),
        ("SMTP_FROM_NAME", "Email__Smtp__FromName"),
        ("EMAIL_FROM_ADDRESS", "Email__Smtp__FromAddress"),
        ("EMAIL_FROM_NAME", "Email__Smtp__FromName"),
        ("EMAIL_VERIFICATION_MINUTES", "Email__VerificationMinutes"),
        ("SUPERADMIN_EMAIL", "SuperAdmin__Email"),
        ("SUPERADMIN_PASSWORD", "SuperAdmin__Password"),
        ("SUPERADMIN_REQUIRE_MFA", "SuperAdmin__RequireMfa"),
    ];

    public static void Load(string startDirectory)
    {
        var file = FindEnvFile(startDirectory);
        if (file is null) return;

        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] is '"' or '\'') && value[^1] == value[0])
                value = value[1..^1];

            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }

        foreach (var (envName, configKey) in ConfigMap)
        {
            var v = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(v) && Environment.GetEnvironmentVariable(configKey) is null)
                Environment.SetEnvironmentVariable(configKey, v);
        }

        // DB_HOST / DB_PORT / DB_NAME / DB_USER / DB_PASSWORD -> ConnectionStrings:Postgres.
        // The builder escapes special characters in the password for us.
        var host = Environment.GetEnvironmentVariable("DB_HOST");
        if (!string.IsNullOrWhiteSpace(host) && Environment.GetEnvironmentVariable(ConnectionStringVar) is null)
        {
            var csb = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = int.TryParse(Environment.GetEnvironmentVariable("DB_PORT"), out var port) ? port : 5432,
                Database = Environment.GetEnvironmentVariable("DB_NAME"),
                Username = Environment.GetEnvironmentVariable("DB_USER"),
                Password = Environment.GetEnvironmentVariable("DB_PASSWORD"),
                GssEncryptionMode = GssEncryptionMode.Disable,
            };
            Environment.SetEnvironmentVariable(ConnectionStringVar, csb.ConnectionString);
        }
    }

    private static string? FindEnvFile(string directory)
    {
        for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, ".env");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}

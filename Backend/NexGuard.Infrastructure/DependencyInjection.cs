using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var cs = config.GetConnectionString("Postgres")
                 ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(cs));
        services.AddScoped<ILogStore, PostgresLogStore>();
        services.AddScoped<ITraceStore, PostgresTraceStore>();
        services.AddScoped<IMetricStore, PostgresMetricStore>();
        services.AddScoped<IApmStore, PostgresApmStore>();
        // Encrypts notification-channel URLs at rest. Keys live in the database so every API instance shares them.
        services.AddDataProtection().SetApplicationName("NexGuard").PersistKeysToDbContext<AppDbContext>();
        return services;
    }
}

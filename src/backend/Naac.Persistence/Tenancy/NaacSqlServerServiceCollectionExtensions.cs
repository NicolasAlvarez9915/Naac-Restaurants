using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Naac.Persistence.Tenancy;

public static class NaacSqlServerServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="NaacDbContext"/> with the tenant session context. Do not replace it with
    /// AddDbContextPool: the interceptor depends on the scope of each request.
    /// </summary>
    public static IServiceCollection AddNaacSqlServer(
        this IServiceCollection services,
        string connectionString)
    {
        if (new SqlConnectionStringBuilder(connectionString).MultipleActiveResultSets)
        {
            throw new InvalidOperationException(
                "MultipleActiveResultSets is not supported with the tenant session context.");
        }

        services.TryAddScoped<TenantContext>();
        services.TryAddScoped<TenantSessionContextInterceptor>();
        return services.AddDbContext<NaacDbContext>((provider, options) => options
            .UseSqlServer(connectionString)
            .AddInterceptors(provider.GetRequiredService<TenantSessionContextInterceptor>()));
    }
}

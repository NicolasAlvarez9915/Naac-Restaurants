using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence;

namespace Naac.SqlServer.Tests;

/// <summary>
/// Disposable database with a unique name. NAAC_TEST_SQLSERVER may select another instance, but any
/// database named in it is ignored: these tests never open an existing database.
/// </summary>
public sealed class SqlServerTestDatabase : IAsyncDisposable
{
    private const string NamePrefix = "NaacRlsTests_";
    private const string DefaultServer =
        "Server=localhost;Integrated Security=True;TrustServerCertificate=True";

    private SqlServerTestDatabase(string connectionString) => ConnectionString = connectionString;

    public string ConnectionString { get; }

    public static async Task<SqlServerTestDatabase> CreateAsync()
    {
        var server = Environment.GetEnvironmentVariable("NAAC_TEST_SQLSERVER");
        var builder = new SqlConnectionStringBuilder(
            string.IsNullOrWhiteSpace(server) ? DefaultServer : server)
        {
            InitialCatalog = NamePrefix + Guid.NewGuid().ToString("N"),
            MultipleActiveResultSets = false
        };
        var database = new SqlServerTestDatabase(builder.ConnectionString);
        await using var context = database.CreateMigrationContext();
        try
        {
            await context.Database.MigrateAsync();
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        return database;
    }

    /// <summary>Context without tenant interceptor, configured like Naac.DbMigrator.</summary>
    public NaacDbContext CreateMigrationContext() =>
        new(new DbContextOptionsBuilder<NaacDbContext>().UseSqlServer(ConnectionString).Options);

    public async ValueTask DisposeAsync()
    {
        var name = new SqlConnectionStringBuilder(ConnectionString).InitialCatalog;
        if (!name.StartsWith(NamePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Refusing to delete a database not created by these tests.");
        }

        await using var context = CreateMigrationContext();
        await context.Database.EnsureDeletedAsync();
    }
}

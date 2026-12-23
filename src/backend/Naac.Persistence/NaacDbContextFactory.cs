using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Naac.Persistence;

public sealed class NaacDbContextFactory : IDesignTimeDbContextFactory<NaacDbContext>
{
    public NaacDbContext CreateDbContext(string[] args)
    {
        const string localDevelopmentConnectionString =
            "Server=localhost;Database=NaacRestaurants;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=False";

        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Naac")
            ?? localDevelopmentConnectionString;

        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        return new NaacDbContext(options);
    }
}

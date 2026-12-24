using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Persistence;

public sealed class NaacDbContext(DbContextOptions<NaacDbContext> options) : DbContext(options)
{
    public DbSet<PlatformCity> PlatformCities => Set<PlatformCity>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Restaurant> Restaurants => Set<Restaurant>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<BranchCityHistory> BranchCityHistory => Set<BranchCityHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NaacDbContext).Assembly);
    }
}

using Microsoft.EntityFrameworkCore;
using Naac.Persistence;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Naac");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Set ConnectionStrings__Naac before running the migrator.");
}

var options = new DbContextOptionsBuilder<NaacDbContext>()
    .UseSqlServer(connectionString)
    .Options;

await using var dbContext = new NaacDbContext(options);
await dbContext.Database.MigrateAsync();

Console.WriteLine("Database migrations completed.");

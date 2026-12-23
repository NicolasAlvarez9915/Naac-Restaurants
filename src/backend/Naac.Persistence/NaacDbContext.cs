using Microsoft.EntityFrameworkCore;

namespace Naac.Persistence;

public sealed class NaacDbContext(DbContextOptions<NaacDbContext> options) : DbContext(options)
{
}

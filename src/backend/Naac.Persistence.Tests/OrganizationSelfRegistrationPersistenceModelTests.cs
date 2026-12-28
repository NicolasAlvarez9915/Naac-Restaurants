using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class OrganizationSelfRegistrationPersistenceModelTests
{
    [Fact]
    public void TemporaryVerificationEntityIsAbsentFromTheCurrentEfModel()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacDirectRegistrationModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;

        Assert.Null(model.FindEntityType(
            "Naac.Persistence.Entities.OrganizationSelfRegistration"));
        Assert.Null(typeof(NaacDbContext).GetProperty("OrganizationSelfRegistrations"));
    }
}

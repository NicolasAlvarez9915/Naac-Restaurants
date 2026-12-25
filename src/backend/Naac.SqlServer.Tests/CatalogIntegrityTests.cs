using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class CatalogIntegrityTests(TenantFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignParentsAreRejectedEvenWhenWritingToTheCurrentTenant(bool otherTenant)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var db = scope.Db.Database;
        await using var transaction = await db.BeginTransactionAsync();
        var a = fixture.A;
        var other = otherTenant ? fixture.B : await CreateSecondRestaurantAsync(db, a);
        var org = a.OrganizationId;
        var restaurant = a.RestaurantId;

        await RejectAsync(db, "FK_Product_Category", $"""
            INSERT dbo.Product (OrganizationId, RestaurantId, CategoryId, Name)
            VALUES ({org}, {restaurant}, {other.CategoryId}, 'Foreign category')
            """);
        await RejectAsync(db, "FK_ProductVariant_Product", $"""
            INSERT dbo.ProductVariant (OrganizationId, RestaurantId, ProductId, Name, Status)
            VALUES ({org}, {restaurant}, {other.ProductId}, 'Foreign product', 1)
            """);
        await RejectAsync(db, "FK_ModifierOption_ModifierGroup", $"""
            INSERT dbo.ModifierOption (OrganizationId, RestaurantId, ModifierGroupId, Name, CreatedAtUtc, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {other.GroupId}, 'Foreign group', SYSUTCDATETIME(), SYSUTCDATETIME())
            """);
        await RejectAsync(db, "FK_ProductModifierGroup_ModifierGroup", $"""
            INSERT dbo.ProductModifierGroup (OrganizationId, RestaurantId, ProductId, ModifierGroupId)
            VALUES ({org}, {restaurant}, {a.ProductId}, {other.GroupId})
            """);
        await RejectAsync(db, "FK_ProductModifierGroup_Product", $"""
            INSERT dbo.ProductModifierGroup (OrganizationId, RestaurantId, ProductId, ModifierGroupId)
            VALUES ({org}, {restaurant}, {other.ProductId}, {a.GroupId})
            """);
        await RejectAsync(db, "FK_BranchProduct_Branch", $"""
            INSERT dbo.BranchProduct (OrganizationId, RestaurantId, BranchId, ProductId, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {other.BranchId}, {a.ProductId}, SYSUTCDATETIME())
            """);
        await RejectAsync(db, "FK_BranchProduct_Product", $"""
            INSERT dbo.BranchProduct (OrganizationId, RestaurantId, BranchId, ProductId, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {a.BranchId}, {other.ProductId}, SYSUTCDATETIME())
            """);
        await RejectAsync(db, "FK_BranchPrice_BranchProduct", $"""
            INSERT dbo.BranchPrice (OrganizationId, RestaurantId, BranchId, ProductId, Amount, ValidFromUtc)
            VALUES ({org}, {restaurant}, {other.BranchId}, {other.ProductId}, 0, '20200101')
            """);
        await RejectAsync(db, "FK_BranchPrice_ProductVariant", $"""
            INSERT dbo.BranchPrice (OrganizationId, RestaurantId, BranchId, ProductId, ProductVariantId, Amount, ValidFromUtc)
            VALUES ({org}, {restaurant}, {a.BranchId}, {a.ProductId}, {other.VariantId}, 0, '20200101')
            """);
        await RejectAsync(db, "FK_BranchModifierOptionPrice_ModifierOption", $"""
            INSERT dbo.BranchModifierOptionPrice
                (OrganizationId, RestaurantId, BranchId, ProductId, ModifierGroupId, ModifierOptionId, Amount, ValidFromUtc)
            VALUES ({org}, {restaurant}, {a.BranchId}, {a.ProductId}, {a.GroupId}, {other.OptionId}, 0, '20200101')
            """);
    }

    [Fact]
    public async Task PricesRequireTheExactProductVariantAndAssociatedGroupWithinOneRestaurant()
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var db = scope.Db.Database;
        await using var transaction = await db.BeginTransactionAsync();
        var a = fixture.A;
        await db.ExecuteSqlAsync($"""
            INSERT dbo.BranchProduct (OrganizationId, RestaurantId, BranchId, ProductId, UpdatedAtUtc)
            VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.BranchId}, {a.SpareProductId}, SYSUTCDATETIME())
            """);
        await RejectAsync(db, "FK_BranchPrice_ProductVariant", $"""
            INSERT dbo.BranchPrice (OrganizationId, RestaurantId, BranchId, ProductId, ProductVariantId, Amount, ValidFromUtc)
            VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.BranchId}, {a.SpareProductId}, {a.VariantId}, 0, '20200101')
            """);
        await RejectAsync(db, "FK_BranchModifierOptionPrice_ProductModifierGroup", $"""
            INSERT dbo.BranchModifierOptionPrice
                (OrganizationId, RestaurantId, BranchId, ProductId, ModifierGroupId, ModifierOptionId, Amount, ValidFromUtc)
            VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.BranchId}, {a.SpareProductId}, {a.GroupId}, {a.OptionId}, 0, '20200101')
            """);
    }

    [Theory]
    [InlineData("Base", "UQ_BranchPrice_CurrentBase")]
    [InlineData("Variant", "UQ_BranchPrice_CurrentVariant")]
    [InlineData("Option", "UQ_BranchModifierOptionPrice_Current")]
    public async Task OnlyOneCurrentNonNegativePriceIsAllowedPerTarget(string target, string index)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var db = scope.Db.Database;
        await using var transaction = await db.BeginTransactionAsync();
        var a = fixture.A;
        var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var table = target == "Option" ? "BranchModifierOptionPrice" : "BranchPrice";
        Guid? variant = target == "Variant" ? a.VariantId : null;
        FormattableString Insert(decimal amount, DateTime? end)
        {
            if (target == "Option")
            {
                return $"""
                    INSERT dbo.BranchModifierOptionPrice
                        (OrganizationId, RestaurantId, BranchId, ProductId, ModifierGroupId, ModifierOptionId,
                         Amount, ValidFromUtc, ValidToUtc, ChangedByUserId)
                    VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.BranchId}, {a.ProductId}, {a.GroupId}, {a.OptionId},
                            {amount}, {start}, {end}, {fixture.Administrator.Id})
                    """;
            }

            return $"""
                INSERT dbo.BranchPrice
                    (OrganizationId, RestaurantId, BranchId, ProductId, ProductVariantId, Amount, ValidFromUtc, ValidToUtc, ChangedByUserId)
                VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.BranchId}, {a.ProductId}, {variant},
                        {amount}, {start}, {end}, {fixture.Administrator.Id})
                """;
        }

        var next = start.AddMilliseconds(1);
        await RejectAsync(db, $"CK_{table}_Amount", Insert(-0.01m, next));
        await RejectAsync(db, $"CK_{table}_ValidToUtc", Insert(0, start));
        await RejectAsync(db, $"CK_{table}_ValidToUtc", Insert(0, start.AddMilliseconds(-1)));
        Assert.Equal(1, await db.ExecuteSqlAsync(Insert(0, next)));
        start = next;
        if (target == "Base")
        {
            Assert.Equal(1, await db.ExecuteSqlAsync(Insert(123.45m, null)));
        }

        var duplicate = await Assert.ThrowsAsync<SqlException>(() => db.ExecuteSqlAsync(Insert(1, null)));
        Assert.Equal(2601, duplicate.Number);
        Assert.Contains(index, duplicate.Message);
    }

    [Theory]
    [InlineData(-1, 1, "MinimumSelections")]
    [InlineData(0, 0, "MaximumSelections")]
    [InlineData(0, 101, "MaximumSelections")]
    [InlineData(2, 1, "SelectionRange")]
    public async Task SelectionLimitsAreEnforced(int min, int max, string constraint)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var a = fixture.A;
        await using var transaction = await scope.Db.Database.BeginTransactionAsync();
        await RejectAsync(scope.Db.Database, $"CK_ProductModifierGroup_{constraint}", $"""
            INSERT dbo.ProductModifierGroup (OrganizationId, RestaurantId, ProductId, ModifierGroupId, MinimumSelections, MaximumSelections)
            VALUES ({a.OrganizationId}, {a.RestaurantId}, {a.SpareProductId}, {a.GroupId}, {min}, {max})
            """);
    }

    private static async Task RejectAsync(DatabaseFacade db, string constraint, FormattableString sql)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => db.ExecuteSqlAsync(sql));
        Assert.Equal(547, error.Number);
        Assert.Contains(constraint, error.Message);
    }

    private async Task<SeededTenant> CreateSecondRestaurantAsync(DatabaseFacade db, SeededTenant owner)
    {
        var second = new SeededTenant(owner.OrganizationId, Guid.NewGuid(), Guid.NewGuid(),
            owner.RoleId, owner.AdministratorMembershipId, owner.OtherMembershipId);
        var org = owner.OrganizationId;
        var restaurant = second.RestaurantId;
        await db.ExecuteSqlAsync($"""
            INSERT dbo.Restaurant (OrganizationId, RestaurantId, Name) VALUES ({org}, {restaurant}, 'Other');
            INSERT dbo.Branch (OrganizationId, RestaurantId, BranchId, CityId, Name, Address)
            VALUES ({org}, {restaurant}, {second.BranchId}, {fixture.CityId}, 'Other', 'Other');
            INSERT dbo.Category (OrganizationId, RestaurantId, CategoryId, Name) VALUES ({org}, {restaurant}, {second.CategoryId}, 'Lunch');
            INSERT dbo.Product (OrganizationId, RestaurantId, ProductId, CategoryId, Name)
            VALUES ({org}, {restaurant}, {second.ProductId}, {second.CategoryId}, 'Soup');
            INSERT dbo.ProductVariant (OrganizationId, RestaurantId, ProductVariantId, ProductId, Name, Status)
            VALUES ({org}, {restaurant}, {second.VariantId}, {second.ProductId}, 'Large', 1);
            INSERT dbo.ModifierGroup (OrganizationId, RestaurantId, ModifierGroupId, Name, CreatedAtUtc, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {second.GroupId}, 'Sides', SYSUTCDATETIME(), SYSUTCDATETIME());
            INSERT dbo.ModifierOption (OrganizationId, RestaurantId, ModifierGroupId, ModifierOptionId, Name, CreatedAtUtc, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {second.GroupId}, {second.OptionId}, 'Bread', SYSUTCDATETIME(), SYSUTCDATETIME());
            INSERT dbo.BranchProduct (OrganizationId, RestaurantId, BranchId, ProductId, UpdatedAtUtc)
            VALUES ({org}, {restaurant}, {second.BranchId}, {second.ProductId}, SYSUTCDATETIME());
            """);
        return second;
    }
}

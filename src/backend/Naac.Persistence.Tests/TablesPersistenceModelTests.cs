using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class TablesPersistenceModelTests
{
    private readonly IModel _model;

    public TablesPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacTablesModelTests;Trusted_Connection=True")
            .Options;
        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(DiningTable), "DiningTableId", 1, 4, 2)]
    [InlineData(typeof(DiningTableStatusHistory), "DiningTableStatusHistoryId", 3, 2, 1)]
    [InlineData(typeof(TableSession), "TableSessionId", 3, 2, 2)]
    [InlineData(typeof(TableSessionOrder), "OrganizationId,RestaurantId,BranchId,TableSessionId,OrderId", 3, 0, 1)]
    [InlineData(typeof(TableSessionHistory), "TableSessionHistoryId", 4, 3, 1)]
    [InlineData(typeof(TableBill), "TableBillId", 2, 3, 2)]
    [InlineData(typeof(TableBillLine), "TableBillLineId", 3, 1, 1)]
    [InlineData(typeof(TableBillLineHistory), "TableBillLineHistoryId", 6, 2, 1)]
    public void PhysicalContract(Type type, string key, int references, int checks, int indexes)
    {
        var entity = _model.FindEntityType(type)!;
        Assert.Equal(type.Name, entity.GetTableName());
        Assert.Equal(key.Split(','), entity.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal(checks, entity.GetCheckConstraints().Count());
        Assert.Equal(indexes, entity.GetIndexes().Count());
        Assert.Equal(references, entity.GetForeignKeys().Count());

        foreach (var foreignKey in entity.GetForeignKeys())
        {
            Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
            if (foreignKey.PrincipalEntityType.FindProperty("OrganizationId") is not null)
                Assert.Equal("OrganizationId", foreignKey.Properties[0].Name);
        }

        foreach (var property in entity.GetProperties())
        {
            var clr = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (clr == typeof(DateTime)) Assert.Equal("datetime2(3)", property.GetColumnType());
            if (clr.IsEnum)
            {
                Assert.Equal("tinyint", property.GetColumnType());
                Assert.Equal(
                    Enumerable.Range(1, Enum.GetValuesAsUnderlyingType(clr).Length),
                    Enum.GetValuesAsUnderlyingType(clr).Cast<byte>().Select(value => (int)value));
            }
        }
    }

    [Fact]
    public void TablesHaveApprovedLengthsDefaultsChecksAndConcurrencyTokens()
    {
        var diningTable = _model.FindEntityType(typeof(DiningTable))!;
        Assert.Equal("nvarchar(40)", diningTable.FindProperty(nameof(DiningTable.Code))!.GetColumnType());
        Assert.Equal("nvarchar(80)", diningTable.FindProperty(nameof(DiningTable.Name))!.GetColumnType());
        Assert.Equal("smallint", diningTable.FindProperty(nameof(DiningTable.Capacity))!.GetColumnType());
        Assert.Equal(DiningTableStatus.Available,
            diningTable.FindProperty(nameof(DiningTable.Status))!.GetDefaultValue());
        AssertRowVersion(diningTable, nameof(DiningTable.Version));
        Assert.Contains(diningTable.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "OrganizationId", "BranchId", "Code" }));

        var session = _model.FindEntityType(typeof(TableSession))!;
        Assert.Equal(TableSessionStatus.Active,
            session.FindProperty(nameof(TableSession.Status))!.GetDefaultValue());
        Assert.True(session.FindProperty(nameof(TableSession.ClosedAtUtc))!.IsNullable);
        Assert.True(session.FindProperty(nameof(TableSession.ClosedByUserId))!.IsNullable);
        AssertRowVersion(session, nameof(TableSession.Version));
        var activeSessionIndex = Assert.Single(session.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_TableSession_ActiveTable");
        Assert.True(activeSessionIndex.IsUnique);
        Assert.Equal("[Status] IN (1,2)", activeSessionIndex.GetFilter());

        var bill = _model.FindEntityType(typeof(TableBill))!;
        Assert.Equal(TableBillStatus.Open, bill.FindProperty(nameof(TableBill.Status))!.GetDefaultValue());
        Assert.True(bill.FindProperty(nameof(TableBill.ClosedAtUtc))!.IsNullable);
        AssertRowVersion(bill, nameof(TableBill.Version));

        var billLine = _model.FindEntityType(typeof(TableBillLine))!;
        Assert.Equal("int", billLine.FindProperty(nameof(TableBillLine.Quantity))!.GetColumnType());
        AssertRowVersion(billLine, nameof(TableBillLine.Version));
        Assert.Contains(billLine.GetCheckConstraints(), check =>
            check.Name == "CK_TableBillLine_Quantity"
            && check.Sql.Contains("[Quantity] BETWEEN 1 AND 999", StringComparison.Ordinal));
    }

    [Fact]
    public void SessionOrderAndBillLineForeignKeysPreserveSessionAndBranchOwnership()
    {
        var sessionOrder = _model.FindEntityType(typeof(TableSessionOrder))!;
        Assert.Equal(
            new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "OrderId" },
            sessionOrder.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal("datetime2(3)",
            sessionOrder.FindProperty(nameof(TableSessionOrder.CreatedAtUtc))!.GetColumnType());
        Assert.Contains(sessionOrder.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" }));
        Assert.Contains(sessionOrder.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(TableSession)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId" }));
        Assert.Contains(sessionOrder.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Order)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" }));

        var line = _model.FindEntityType(typeof(OrderLine))!;
        Assert.Contains(line.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Order)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" }));

        var billLine = _model.FindEntityType(typeof(TableBillLine))!;
        Assert.Contains(billLine.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(TableBill)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId" }));
        Assert.Contains(billLine.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(TableSessionOrder)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "OrderId" }));
        Assert.Contains(billLine.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrderLine)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" }));

        var history = _model.FindEntityType(typeof(TableBillLineHistory))!;
        Assert.Contains(history.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(TableSessionOrder)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "OrderId" }));
        Assert.Contains(history.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrderLine)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId" }));
    }

    private static void AssertRowVersion(IReadOnlyEntityType entity, string propertyName)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal("rowversion", property.GetColumnType());
        Assert.True(property.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, property.ValueGenerated);
    }
}

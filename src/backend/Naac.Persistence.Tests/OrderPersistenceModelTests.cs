using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class OrderPersistenceModelTests
{
    private readonly IModel _model;

    public OrderPersistenceModelTests()
    {
        using var db = new NaacDbContextFactory().CreateDbContext([]);
        _model = db.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(Customer), "CustomerId", 1, 2, 1)]
    [InlineData(typeof(CustomerConsent), "CustomerConsentId", 1, 4, 1)]
    [InlineData(typeof(BranchOrderCounter), "OrganizationId,BranchId", 1, 1, 0)]
    [InlineData(typeof(Order), "OrderId", 3, 5, 2)]
    [InlineData(typeof(OrderLine), "OrderLineId", 3, 3, 0)]
    [InlineData(typeof(OrderLineModifier), "OrderLineModifierId", 3, 1, 1)]
    [InlineData(typeof(OrderStatusHistory), "OrderStatusHistoryId", 2, 2, 1)]
    [InlineData(typeof(OrderLineStatusHistory), "OrderLineStatusHistoryId", 2, 2, 1)]
    [InlineData(typeof(OrderDeliveryCorrection), "OrderDeliveryCorrectionId", 6, 3, 3)]
    public void PhysicalContract(Type type, string key, int references, int checks, int indexes)
    {
        var entity = _model.FindEntityType(type)!;
        Assert.Equal(type.Name, entity.GetTableName());
        Assert.Equal(key.Split(','), entity.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Equal(checks, entity.GetCheckConstraints().Count());
        Assert.Equal(indexes, entity.GetIndexes().Count());
        Assert.Equal(references, entity.GetForeignKeys().Count());

        foreach (var foreignKey in entity.GetForeignKeys())
        {
            Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
            if (foreignKey.PrincipalEntityType.FindProperty("OrganizationId") is not null)
            {
                Assert.Equal("OrganizationId", foreignKey.Properties[0].Name);
                Assert.Equal("OrganizationId", foreignKey.PrincipalKey.Properties[0].Name);
            }
        }

        foreach (var property in entity.GetProperties())
        {
            var clr = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (clr == typeof(DateTime)) Assert.Equal("datetime2(3)", property.GetColumnType());
            if (clr == typeof(decimal)) Assert.Equal("decimal(19,2)", property.GetColumnType());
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
    public void OrderKeysRelationshipsDefaultsAndRequiredPrecisionMatchTheContract()
    {
        var customer = _model.FindEntityType(typeof(Customer))!;
        Assert.Equal(new[] { "OrganizationId", "CustomerId" },
            customer.GetKeys().Single(key => !key.IsPrimaryKey()).Properties.Select(p => p.Name));
        Assert.Equal("nvarchar(160)", customer.FindProperty(nameof(Customer.DisplayName))!.GetColumnType());
        Assert.Equal("nvarchar(254)", customer.FindProperty(nameof(Customer.Email))!.GetColumnType());
        Assert.Equal("varchar(16)", customer.FindProperty(nameof(Customer.PhoneE164))!.GetColumnType());
        Assert.Equal(CustomerStatus.Active,
            customer.FindProperty(nameof(Customer.Status))!.GetDefaultValue());

        var consent = _model.FindEntityType(typeof(CustomerConsent))!;
        Assert.Equal("nvarchar(40)", consent.FindProperty(nameof(CustomerConsent.PolicyVersion))!.GetColumnType());
        Assert.False(consent.FindProperty(nameof(CustomerConsent.CustomerId))!.IsNullable);
        Assert.True(consent.GetIndexes().Single().IsDescending![^1]);

        var counter = _model.FindEntityType(typeof(BranchOrderCounter))!;
        Assert.Equal(1L, counter.FindProperty(nameof(BranchOrderCounter.NextOrderNumber))!.GetDefaultValue());

        var order = _model.FindEntityType(typeof(Order))!;
        Assert.True(order.FindProperty(nameof(Order.CustomerId))!.IsNullable);
        Assert.Equal("char(3)", order.FindProperty(nameof(Order.CurrencyCode))!.GetColumnType());
        Assert.Equal("binary(32)", order.FindProperty(nameof(Order.RequestHash))!.GetColumnType());
        Assert.Equal(OrderStatus.Open, order.FindProperty(nameof(Order.Status))!.GetDefaultValue());
        Assert.Equal(OrderPaymentStatus.Unpaid,
            order.FindProperty(nameof(Order.PaymentStatus))!.GetDefaultValue());
        Assert.Equal("rowversion", order.FindProperty(nameof(Order.Version))!.GetColumnType());
        Assert.True(order.FindProperty(nameof(Order.Version))!.IsConcurrencyToken);
        Assert.Contains(order.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "OrganizationId", "OrderId" }));
        Assert.Contains(order.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" }));

        var line = _model.FindEntityType(typeof(OrderLine))!;
        Assert.Equal(OrderLineStatus.Open,
            line.FindProperty(nameof(OrderLine.Status))!.GetDefaultValue());
        Assert.False(line.FindProperty(nameof(OrderLine.BranchId))!.IsNullable);
        Assert.True(line.FindProperty(nameof(OrderLine.ProductVariantId))!.IsNullable);
        Assert.Contains(line.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "OrganizationId", "OrderId", "OrderLineId" }));
        Assert.Contains(line.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[]
            {
                "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId"
            }));
        Assert.Contains(line.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[]
            {
                "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId"
            }));

        var lineVariantForeignKey = Assert.Single(line.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(ProductVariant));
        Assert.Equal(
            new[] { "OrganizationId", "RestaurantId", "ProductId", "ProductVariantId" },
            lineVariantForeignKey.Properties.Select(property => property.Name));
        Assert.All(new[] { typeof(Order), typeof(OrderLine) }, type =>
        {
            var version = _model.FindEntityType(type)!.FindProperty("Version");
            if (version is not null)
            {
                Assert.True(version.IsConcurrencyToken);
                Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
            }
        });

        var correction = _model.FindEntityType(typeof(OrderDeliveryCorrection))!;
        Assert.Equal("binary(32)", correction.FindProperty(nameof(OrderDeliveryCorrection.RequestHash))!.GetColumnType());
        Assert.Equal("varchar(40)", correction.FindProperty(nameof(OrderDeliveryCorrection.ReasonCode))!.GetColumnType());
        Assert.Equal("nvarchar(160)",
            correction.FindProperty(nameof(OrderDeliveryCorrection.ActualDeliveredProductNameSnapshot))!.GetColumnType());
        Assert.Equal("nvarchar(160)",
            correction.FindProperty(nameof(OrderDeliveryCorrection.ActualDeliveredVariantNameSnapshot))!.GetColumnType());
        Assert.Equal("nvarchar(500)", correction.FindProperty(nameof(OrderDeliveryCorrection.ReasonText))!.GetColumnType());
        Assert.True(correction.FindProperty(nameof(OrderDeliveryCorrection.ActualDeliveredProductVariantId))!.IsNullable);
        Assert.True(correction.FindProperty(nameof(OrderDeliveryCorrection.ActualDeliveredVariantNameSnapshot))!.IsNullable);
        Assert.Equal("rowversion", correction.FindProperty(nameof(OrderDeliveryCorrection.Version))!.GetColumnType());
        Assert.True(correction.FindProperty(nameof(OrderDeliveryCorrection.Version))!.IsConcurrencyToken);
        Assert.Contains(correction.GetKeys(), key => key.Properties.Select(property => property.Name)
            .SequenceEqual(new[] { "OrganizationId", "OrderDeliveryCorrectionId" }));
        var correctionLineForeignKeys = correction.GetForeignKeys().Where(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrderLine)).ToArray();
        Assert.Equal(2, correctionLineForeignKeys.Length);
        Assert.Contains(correctionLineForeignKeys, foreignKey =>
            foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "OrderId", "OriginalOrderLineId" }));
        Assert.Contains(correctionLineForeignKeys, foreignKey =>
            foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "OrderId", "ReplacementOrderLineId" }));
        Assert.Contains(correction.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Order)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId" }));
        Assert.Contains(correction.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Product)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "RestaurantId", "ActualDeliveredProductId" }));
        Assert.Contains(correction.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(ProductVariant)
            && foreignKey.Properties.Select(property => property.Name).SequenceEqual(
                new[]
                {
                    "OrganizationId", "RestaurantId", "ActualDeliveredProductId",
                    "ActualDeliveredProductVariantId"
                }));
        Assert.Contains(correction.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(NaacUser)
            && foreignKey.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "CreatedByUserId" }));
        Assert.DoesNotContain(correction.GetIndexes(), index =>
            index.Properties.Any(property => property.Name == nameof(OrderDeliveryCorrection.OriginalOrderLineId))
            && index.IsUnique);
        Assert.Contains(correction.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "OrganizationId", "IdempotencyKey" }));
        Assert.Contains(correction.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "OrganizationId", "ReplacementOrderLineId" }));
        Assert.Contains(correction.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "OrganizationId", "OrderId", "CreatedAtUtc" }));
        var correctionQuantityCheck = Assert.Single(correction.GetCheckConstraints(), check =>
            check.Name == "CK_OrderDeliveryCorrection_Quantity");
        Assert.Contains("[Quantity] BETWEEN 1 AND 999", correctionQuantityCheck.Sql);
        var correctionDistinctLinesCheck = Assert.Single(correction.GetCheckConstraints(), check =>
            check.Name == "CK_OrderDeliveryCorrection_DistinctLines");
        Assert.Equal("[OriginalOrderLineId] <> [ReplacementOrderLineId]", correctionDistinctLinesCheck.Sql);
        var correctionReasonCheck = Assert.Single(correction.GetCheckConstraints(), check =>
            check.Name == "CK_OrderDeliveryCorrection_ReasonCode");
        Assert.Contains("RESTAURANT_DELIVERY_ERROR", correctionReasonCheck.Sql);
    }

    [Theory]
    [InlineData(typeof(OrderStatusHistory), "CK_OrderStatusHistory_Status")]
    [InlineData(typeof(OrderLineStatusHistory), "CK_OrderLineStatusHistory_Status")]
    public void NullHistoryFromStatusIsAllowedOnlyForOpen(Type type, string constraintName)
    {
        var constraint = Assert.Single(_model.FindEntityType(type)!.GetCheckConstraints(),
            check => check.Name == constraintName);

        Assert.Contains("[FromStatus] IS NULL AND [ToStatus] = 1", constraint.Sql);
        Assert.Contains("[FromStatus] IS NOT NULL AND [FromStatus] IN", constraint.Sql);
    }
}

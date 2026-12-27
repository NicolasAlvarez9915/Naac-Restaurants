using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class KitchenPersistenceModelTests
{
    private readonly IModel _model;

    public KitchenPersistenceModelTests()
    {
        using var db = new NaacDbContextFactory().CreateDbContext([]);
        _model = db.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(KitchenStation), "KitchenStationId", 3, 3, 2)]
    [InlineData(typeof(KitchenRoute), "KitchenRouteId", 6, 1, 2)]
    [InlineData(typeof(KitchenRound), "KitchenRoundId", 2, 1, 2)]
    [InlineData(typeof(KitchenTicket), "KitchenTicketId", 3, 0, 1)]
    [InlineData(typeof(KitchenTicketLine), "KitchenTicketLineId", 2, 0, 1)]
    [InlineData(typeof(OrderLineInventoryReservation), "OrderLineInventoryReservationId", 6, 5, 1)]
    [InlineData(typeof(OrderLineInventoryReservationHistory), "OrderLineInventoryReservationHistoryId", 2, 1, 1)]
    public void PhysicalContract(Type type, string primaryKey, int references, int checks, int indexes)
    {
        var entity = _model.FindEntityType(type)!;
        Assert.Equal(type.Name, entity.GetTableName());
        Assert.Equal(primaryKey, Assert.Single(entity.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(references, entity.GetForeignKeys().Count());
        Assert.Equal(checks, entity.GetCheckConstraints().Count());
        Assert.Equal(indexes, entity.GetIndexes().Count());
        Assert.All(entity.GetForeignKeys(), foreignKey =>
            Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));

        foreach (var property in entity.GetProperties())
        {
            var clr = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (clr == typeof(DateTime)) Assert.Equal("datetime2(3)", property.GetColumnType());
            if (clr == typeof(decimal)) Assert.Equal("decimal(19,6)", property.GetColumnType());
            if (clr == typeof(byte[]))
            {
                if (property.Name == "Version")
                {
                    Assert.Equal("rowversion", property.GetColumnType());
                    Assert.True(property.IsConcurrencyToken);
                }
                if (property.Name == "RequestHash") Assert.Equal("binary(32)", property.GetColumnType());
            }
            if (clr.IsEnum) Assert.Equal("tinyint", property.GetColumnType());
        }
    }

    [Fact]
    public void CandidateKeysAndTicketRelationshipsKeepOrderStationAndBranchTogether()
    {
        AssertContainsKey<KitchenStation>(
            nameof(KitchenStation.OrganizationId), nameof(KitchenStation.BranchId),
            nameof(KitchenStation.KitchenStationId));
        AssertContainsKey<Order>(
            nameof(Order.OrganizationId), nameof(Order.RestaurantId),
            nameof(Order.BranchId), nameof(Order.OrderId));
        AssertContainsKey<KitchenRound>(
            nameof(KitchenRound.OrganizationId), nameof(KitchenRound.RestaurantId),
            nameof(KitchenRound.BranchId), nameof(KitchenRound.OrderId),
            nameof(KitchenRound.KitchenRoundId));
        AssertContainsKey<KitchenTicket>(
            nameof(KitchenTicket.OrganizationId), nameof(KitchenTicket.RestaurantId),
            nameof(KitchenTicket.BranchId), nameof(KitchenTicket.OrderId),
            nameof(KitchenTicket.KitchenTicketId));
        AssertContainsKey<OrderLineInventoryReservation>(
            nameof(OrderLineInventoryReservation.OrganizationId),
            nameof(OrderLineInventoryReservation.OrderLineInventoryReservationId));

        var ticketRound = Assert.Single(_model.FindEntityType(typeof(KitchenTicket))!.GetForeignKeys(),
            foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(KitchenRound));
        Assert.Equal(
            new[] { "OrganizationId", "RestaurantId", "BranchId", "OrderId", "KitchenRoundId" },
            ticketRound.Properties.Select(property => property.Name));
        var ticketLine = Assert.Single(_model.FindEntityType(typeof(KitchenTicketLine))!.GetForeignKeys(),
            foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(OrderLine));
        Assert.Equal(
            new[] { "OrganizationId", "RestaurantId", "OrderId", "OrderLineId" },
            ticketLine.Properties.Select(property => property.Name));

        var station = _model.FindEntityType(typeof(KitchenStation))!;
        Assert.Equal(true, station.FindProperty(nameof(KitchenStation.IsActive))!.GetDefaultValue());
        Assert.Equal(false, station.FindProperty(nameof(KitchenStation.IsDefault))!.GetDefaultValue());
        Assert.Equal(0, station.FindProperty(nameof(KitchenStation.DisplayOrder))!.GetDefaultValue());
        Assert.Equal("varchar(40)", station.FindProperty(nameof(KitchenStation.Code))!.GetColumnType());
        Assert.Equal("nvarchar(120)", station.FindProperty(nameof(KitchenStation.Name))!.GetColumnType());
        Assert.Equal("[IsActive] = 1 AND [IsDefault] = 1",
            Assert.Single(station.GetIndexes(), index => index.GetFilter() is not null).GetFilter());

        var balance = _model.FindEntityType(typeof(InventoryBalance))!;
        Assert.Equal(0m, balance.FindProperty(nameof(InventoryBalance.ReservedBaseQuantity))!.GetDefaultValue());
        Assert.Equal("decimal(19,6)",
            balance.FindProperty(nameof(InventoryBalance.ReservedBaseQuantity))!.GetColumnType());
        Assert.Contains(balance.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_InventoryBalance_ReservedBaseQuantity"
            && constraint.Sql.Contains("[ReservedBaseQuantity] >= 0")
            && constraint.Sql.Contains("[ReservedBaseQuantity] <= [OnHandBaseQuantity]"));
    }

    [Fact]
    public void ForeignKeysRetainTenantRestaurantBranchOrderAndInventoryIdentity()
    {
        AssertForeignKey<KitchenStation, Branch>("OrganizationId", "RestaurantId", "BranchId");
        AssertForeignKey<KitchenRoute, Branch>("OrganizationId", "RestaurantId", "BranchId");
        AssertForeignKey<KitchenRoute, KitchenStation>(
            "OrganizationId", "RestaurantId", "BranchId", "KitchenStationId");
        AssertForeignKey<KitchenRoute, Product>("OrganizationId", "RestaurantId", "ProductId");
        AssertForeignKey<KitchenRoute, Category>("OrganizationId", "RestaurantId", "CategoryId");
        AssertForeignKey<KitchenRound, Order>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId");
        AssertForeignKey<KitchenTicket, KitchenRound>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId", "KitchenRoundId");
        AssertForeignKey<KitchenTicket, KitchenStation>(
            "OrganizationId", "RestaurantId", "BranchId", "KitchenStationId");
        AssertForeignKey<KitchenTicketLine, KitchenTicket>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId", "KitchenTicketId");
        AssertForeignKey<KitchenTicketLine, OrderLine>(
            "OrganizationId", "RestaurantId", "OrderId", "OrderLineId");
        AssertForeignKey<OrderLineInventoryReservation, Order>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId");
        AssertForeignKey<OrderLineInventoryReservation, OrderLine>(
            "OrganizationId", "RestaurantId", "OrderId", "OrderLineId");
        AssertForeignKey<OrderLineInventoryReservation, Branch>("OrganizationId", "BranchId");
        AssertForeignKey<OrderLineInventoryReservation, InventoryBalance>(
            "OrganizationId", "BranchId", "InventoryItemId");
        AssertForeignKey<OrderLineInventoryReservation, InventoryItem>(
            "OrganizationId", "InventoryItemId");
        AssertForeignKey<OrderLineInventoryReservationHistory, OrderLineInventoryReservation>(
            "OrganizationId", "OrderLineInventoryReservationId");
    }

    [Fact]
    public void ReservationAndHistoryChecksAndIndexesMatchTheApprovedLifecycle()
    {
        var reservation = _model.FindEntityType(typeof(OrderLineInventoryReservation))!;
        Assert.Equal("UQ_OrderLineInventoryReservation_Order_Line_Item",
            Assert.Single(reservation.GetIndexes()).GetDatabaseName());
        Assert.Equal(
            new[] { "OrganizationId", "OrderLineInventoryReservationId" },
            Assert.Single(reservation.GetKeys(), key => !key.IsPrimaryKey()).Properties
                .Select(property => property.Name));
        Assert.Equal("decimal(19,6)",
            reservation.FindProperty(nameof(OrderLineInventoryReservation.BaseQuantity))!.GetColumnType());
        Assert.True(reservation.FindProperty(nameof(OrderLineInventoryReservation.ResolvedAtUtc))!.IsNullable);
        Assert.True(reservation.FindProperty(nameof(OrderLineInventoryReservation.InventoryRecipeId))!.IsNullable);
        Assert.True(reservation.FindProperty(nameof(OrderLineInventoryReservation.RecipeVersionNumber))!.IsNullable);

        var history = _model.FindEntityType(typeof(OrderLineInventoryReservationHistory))!;
        var transition = Assert.Single(history.GetCheckConstraints());
        Assert.Contains("[FromStatus] IS NULL AND [ToStatus] = 1", transition.Sql);
        Assert.Contains("[FromStatus] = 1 AND [ToStatus] IN (2,3)", transition.Sql);
        Assert.Equal(
            new[] { "OrganizationId", "OrderLineInventoryReservationId", "ChangedAtUtc" },
            Assert.Single(history.GetIndexes()).Properties.Select(property => property.Name));

        var routes = _model.FindEntityType(typeof(KitchenRoute))!;
        Assert.True(Assert.Single(routes.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_KitchenRoute_Branch_Product").IsUnique);
        Assert.Equal("[ProductId] IS NOT NULL",
            Assert.Single(routes.GetIndexes(), index =>
                index.GetDatabaseName() == "UQ_KitchenRoute_Branch_Product").GetFilter());
        Assert.Equal("[CategoryId] IS NOT NULL",
            Assert.Single(routes.GetIndexes(), index =>
                index.GetDatabaseName() == "UQ_KitchenRoute_Branch_Category").GetFilter());
    }

    private void AssertForeignKey<TDependent, TPrincipal>(params string[] properties)
    {
        var foreignKey = Assert.Single(_model.FindEntityType(typeof(TDependent))!.GetForeignKeys(),
            key => key.PrincipalEntityType.ClrType == typeof(TPrincipal));
        Assert.Equal(properties, foreignKey.Properties.Select(property => property.Name));
        Assert.Equal(properties, foreignKey.PrincipalKey.Properties.Select(property => property.Name));
    }

    private void AssertContainsKey<TEntity>(params string[] properties)
    {
        var entity = _model.FindEntityType(typeof(TEntity))!;
        Assert.Contains(entity.GetKeys(), key =>
            key.Properties.Select(property => property.Name).SequenceEqual(properties));
    }
}

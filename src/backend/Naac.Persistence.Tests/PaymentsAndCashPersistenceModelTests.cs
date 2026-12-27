using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class PaymentsAndCashPersistenceModelTests
{
    private readonly IModel _model;

    public PaymentsAndCashPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacPaymentsModelTests;Trusted_Connection=True")
            .Options;
        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(CashRegister), "CashRegisterId", 1, 3, 1)]
    [InlineData(typeof(CashSession), "CashSessionId", 3, 3, 1)]
    [InlineData(typeof(Payment), "PaymentId", 4, 4, 1)]
    [InlineData(typeof(PaymentAllocation), "PaymentAllocationId", 3, 1, 0)]
    [InlineData(typeof(PaymentRefund), "PaymentRefundId", 3, 3, 1)]
    [InlineData(typeof(PaymentRefundAllocation), "PaymentRefundAllocationId", 3, 1, 1)]
    [InlineData(typeof(CashMovement), "CashMovementId", 4, 5, 4)]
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
    public void CashAndPaymentColumnsKeysDefaultsAndIndexesMatchTheApprovedContract()
    {
        var register = _model.FindEntityType(typeof(CashRegister))!;
        Assert.Equal("nvarchar(40)", register.FindProperty(nameof(CashRegister.Code))!.GetColumnType());
        Assert.Equal("nvarchar(80)", register.FindProperty(nameof(CashRegister.Name))!.GetColumnType());
        Assert.Equal(CashRegisterStatus.Active,
            register.FindProperty(nameof(CashRegister.Status))!.GetDefaultValue());
        AssertRowVersion(register, nameof(CashRegister.Version));
        AssertKey(register,
            "OrganizationId", "RestaurantId", "BranchId", "CashRegisterId");
        AssertIndex(register, "UQ_CashRegister_Branch_Code", true, null,
            "OrganizationId", "BranchId", "Code");

        var session = _model.FindEntityType(typeof(CashSession))!;
        Assert.Equal(CashSessionStatus.Open,
            session.FindProperty(nameof(CashSession.Status))!.GetDefaultValue());
        Assert.Equal("nvarchar(40)",
            session.FindProperty(nameof(CashSession.DifferenceReasonCode))!.GetColumnType());
        Assert.Equal("nvarchar(500)",
            session.FindProperty(nameof(CashSession.DifferenceReasonText))!.GetColumnType());
        AssertRowVersion(session, nameof(CashSession.Version));
        AssertKey(session, "OrganizationId", "RestaurantId", "BranchId", "CashSessionId");
        AssertIndex(session, "UQ_CashSession_OpenRegister", true, "[Status] = 1",
            "OrganizationId", "BranchId", "CashRegisterId");
        AssertCheckContains(session, "CK_CashSession_ClosingAmounts",
            "[DifferenceAmount] = [CountedAmount] - [ClosingExpectedAmount]");
        AssertCheckContains(session, "CK_CashSession_ClosingAmounts", "'CASH_DAMAGE_OR_COUNTERFEIT'");

        var payment = _model.FindEntityType(typeof(Payment))!;
        Assert.Equal("decimal(19,2)", payment.FindProperty(nameof(Payment.Amount))!.GetColumnType());
        Assert.Equal("nvarchar(100)",
            payment.FindProperty(nameof(Payment.ExternalReference))!.GetColumnType());
        Assert.True(payment.FindProperty(nameof(Payment.OrderId))!.IsNullable);
        Assert.True(payment.FindProperty(nameof(Payment.TableSessionId))!.IsNullable);
        Assert.True(payment.FindProperty(nameof(Payment.TableBillId))!.IsNullable);
        Assert.True(payment.FindProperty(nameof(Payment.CashSessionId))!.IsNullable);
        AssertKey(payment, "OrganizationId", "RestaurantId", "BranchId", "PaymentId");
        AssertIndex(payment, "UQ_Payment_Idempotency", true, null,
            "OrganizationId", "BranchId", "RecordedByUserId", "IdempotencyKey");
        AssertCheckContains(payment, "CK_Payment_Destination", "[OrderId] IS NOT NULL");
        AssertCheckContains(payment, "CK_Payment_Destination", "[TableSessionId] IS NOT NULL");
        AssertCheckContains(payment, "CK_Payment_CashSession", "[Method] = 1");

        var allocation = _model.FindEntityType(typeof(PaymentAllocation))!;
        AssertKey(allocation,
            "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId");
        AssertCheckContains(allocation, "CK_PaymentAllocation_Amount", "[Amount] > 0");

        var refund = _model.FindEntityType(typeof(PaymentRefund))!;
        Assert.Equal("decimal(19,2)", refund.FindProperty(nameof(PaymentRefund.Amount))!.GetColumnType());
        Assert.Equal("nvarchar(40)", refund.FindProperty(nameof(PaymentRefund.ReasonCode))!.GetColumnType());
        Assert.Equal("nvarchar(500)", refund.FindProperty(nameof(PaymentRefund.ReasonText))!.GetColumnType());
        AssertKey(refund, "OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId");
        AssertKey(refund, "OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId", "PaymentId");
        AssertIndex(refund, "UQ_PaymentRefund_Idempotency", true, null,
            "OrganizationId", "BranchId", "RefundedByUserId", "IdempotencyKey");
        AssertCheckContains(refund, "CK_PaymentRefund_Amount", "[Amount] > 0");
        AssertCheckContains(refund, "CK_PaymentRefund_ReasonCode", "'OTHER'");
        AssertCheckContains(refund, "CK_PaymentRefund_OtherReason", "TRIM(COALESCE([ReasonText],'')) <> ''");

        var refundAllocation = _model.FindEntityType(typeof(PaymentRefundAllocation))!;
        Assert.Equal("decimal(19,2)",
            refundAllocation.FindProperty(nameof(PaymentRefundAllocation.Amount))!.GetColumnType());
        AssertIndex(refundAllocation, "UQ_PaymentRefundAllocation_Refund_OrderLine", true, null,
            "OrganizationId", "BranchId", "PaymentRefundId", "PaymentId", "OrderId", "OrderLineId");
        AssertCheckContains(refundAllocation, "CK_PaymentRefundAllocation_Amount", "[Amount] > 0");

        var movement = _model.FindEntityType(typeof(CashMovement))!;
        Assert.Equal("nvarchar(40)", movement.FindProperty(nameof(CashMovement.ReasonCode))!.GetColumnType());
        Assert.Equal("nvarchar(500)", movement.FindProperty(nameof(CashMovement.ReasonText))!.GetColumnType());
        Assert.True(movement.FindProperty(nameof(CashMovement.PaymentId))!.IsNullable);
        Assert.True(movement.FindProperty(nameof(CashMovement.RefundId))!.IsNullable);
        AssertIndex(movement, "UQ_CashMovement_Payment", true, "[PaymentId] IS NOT NULL",
            "OrganizationId", "BranchId", "PaymentId");
        AssertIndex(movement, "UQ_CashMovement_Refund", true, "[RefundId] IS NOT NULL",
            "OrganizationId", "BranchId", "RefundId");
        AssertIndex(movement, "UQ_CashMovement_Idempotency", true, null,
            "OrganizationId", "BranchId", "ActorUserId", "IdempotencyKey");
        AssertIndex(movement, "IX_CashMovement_Session_OccurredAtUtc", false, null,
            "OrganizationId", "BranchId", "CashSessionId", "OccurredAtUtc");
        AssertCheckContains(movement, "CK_CashMovement_ReasonCode", "'SALE_PAYMENT'");
        AssertCheckContains(movement, "CK_CashMovement_ReasonCode", "'CASH_REFUND'");
        AssertCheckContains(movement, "CK_CashMovement_ReferenceForm", "[ReasonCode] = 'CASH_REFUND'");
    }

    [Fact]
    public void FinancialForeignKeysUseTenantCandidateKeys()
    {
        AssertForeignKey<CashSession, CashRegister>(
            "OrganizationId", "RestaurantId", "BranchId", "CashRegisterId");
        AssertForeignKey<Payment, Order>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId");
        AssertForeignKey<Payment, TableBill>(
            "OrganizationId", "RestaurantId", "BranchId", "TableSessionId", "TableBillId");
        AssertForeignKey<Payment, CashSession>(
            "OrganizationId", "RestaurantId", "BranchId", "CashSessionId");
        AssertForeignKey<PaymentAllocation, Payment>(
            "OrganizationId", "RestaurantId", "BranchId", "PaymentId");
        AssertForeignKey<PaymentAllocation, OrderLine>(
            "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId");
        AssertForeignKey<PaymentRefund, Payment>(
            "OrganizationId", "RestaurantId", "BranchId", "PaymentId");
        AssertForeignKey<PaymentRefund, CashSession>(
            "OrganizationId", "RestaurantId", "BranchId", "CashSessionId");
        AssertForeignKey<PaymentRefundAllocation, PaymentRefund>(
            "OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId", "PaymentId");
        AssertForeignKey<PaymentRefundAllocation, PaymentAllocation>(
            "OrganizationId", "BranchId", "PaymentId", "OrderId", "OrderLineId");
        AssertForeignKey<CashMovement, Payment>(
            "OrganizationId", "RestaurantId", "BranchId", "PaymentId");
        AssertForeignKey<CashMovement, PaymentRefund>(
            ["OrganizationId", "RestaurantId", "BranchId", "RefundId"],
            ["OrganizationId", "RestaurantId", "BranchId", "PaymentRefundId"]);
        AssertForeignKey<CashMovement, CashSession>(
            "OrganizationId", "RestaurantId", "BranchId", "CashSessionId");
    }

    private void AssertForeignKey<TDependent, TPrincipal>(params string[] columns) =>
        AssertForeignKey<TDependent, TPrincipal>(columns, columns);

    private void AssertForeignKey<TDependent, TPrincipal>(
        string[] dependentColumns,
        string[] principalColumns)
    {
        var dependent = _model.FindEntityType(typeof(TDependent))!;
        var foreignKey = Assert.Single(dependent.GetForeignKeys(), key =>
            key.PrincipalEntityType.ClrType == typeof(TPrincipal)
            && key.Properties.Select(property => property.Name).SequenceEqual(dependentColumns));
        Assert.Equal(principalColumns, foreignKey.PrincipalKey.Properties.Select(property => property.Name));
    }

    private void AssertKey(IReadOnlyEntityType entity, params string[] columns) =>
        Assert.Contains(entity.GetKeys(), key =>
            key.Properties.Select(property => property.Name).SequenceEqual(columns));

    private static void AssertIndex(IReadOnlyEntityType entity, string name, bool unique, string? filter,
        params string[] columns)
    {
        var index = Assert.Single(entity.GetIndexes(), candidate => candidate.GetDatabaseName() == name);
        Assert.Equal(unique, index.IsUnique);
        Assert.Equal(filter, index.GetFilter());
        Assert.Equal(columns, index.Properties.Select(property => property.Name));
    }

    private static void AssertCheckContains(IReadOnlyEntityType entity, string name, string fragment)
    {
        var check = Assert.Single(entity.GetCheckConstraints(), candidate => candidate.Name == name);
        Assert.Contains(fragment, check.Sql, StringComparison.Ordinal);
    }

    private static void AssertRowVersion(IReadOnlyEntityType entity, string propertyName)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal("rowversion", property.GetColumnType());
        Assert.True(property.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, property.ValueGenerated);
    }
}

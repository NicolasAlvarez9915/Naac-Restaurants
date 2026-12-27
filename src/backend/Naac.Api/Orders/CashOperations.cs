using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    private const decimal MaximumCashAmount = 99_999_999_999_999_999.99m;
    private static readonly string[] CashReadPermissions =
    [
        "cash.open", "cash.record_movement", "cash.close", "cash.close_with_difference"
    ];
    private static readonly HashSet<string> ManualCashReasonCodes = new(StringComparer.Ordinal)
    {
        "PETTY_CASH_EXPENSE", "CASH_IN", "CASH_OUT", "CHANGE_FUND", "CORRECTION", "OTHER"
    };
    private static readonly HashSet<string> CashDifferenceReasonCodes = new(StringComparer.Ordinal)
    {
        "COUNTING_ERROR", "CHANGE_GIVEN", "UNRECORDED_CASH_IN", "UNRECORDED_CASH_OUT",
        "CASH_DAMAGE_OR_COUNTERFEIT", "OTHER"
    };

    internal async Task<IResult> CashSessionSummaryAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        HttpContext http)
    {
        var denial = await AuthorizeCashBranchAsync(
            organizationId, restaurantId, branchId, CashReadPermissions, http);
        if (denial is not null) return denial;

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, Ct);
        var register = await LockMainCashRegisterAsync(organizationId, restaurantId, branchId);
        if (register is null) return Results.NotFound();
        if (register.Status != CashRegisterStatus.Active)
            return Results.Conflict(new { error = "La caja MAIN está inactiva." });

        var session = await LockOpenCashSessionAsync(
            organizationId, restaurantId, branchId, register.CashRegisterId);
        if (session is null) return Results.NotFound();
        var movements = await LockCashMovementsAsync(
            organizationId, restaurantId, branchId, session.CashSessionId);
        if (!TryCalculateBalance(session, movements, out var balance))
            return Results.Conflict(new { error = "El saldo esperado excede el rango monetario permitido." });

        await transaction.CommitAsync(Ct);
        return Results.Ok(new CashSessionSummaryResponse(
            register.CashRegisterId,
            register.Code,
            register.Name,
            session.CashSessionId,
            session.Status.ToString(),
            session.OpeningAmount,
            balance.TotalIn,
            balance.TotalOut,
            balance.ExpectedAmount,
            session.Version));
    }

    internal async Task<IResult> OpenCashSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        OpenCashSessionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "cash.open", http);
        if (denial is not null) return denial;
        if (!IsValidCashAmount(request.OpeningAmount, allowZero: true))
            return Results.BadRequest(new { error = "OpeningAmount debe ser COP no negativo con máximo dos decimales." });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var register = await LockMainCashRegisterAsync(organizationId, restaurantId, branchId);
            if (register is null)
            {
                var now = UtcNow();
                register = new CashRegister
                {
                    CashRegisterId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    Code = "MAIN",
                    Name = "Caja principal",
                    Status = CashRegisterStatus.Active,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.CashRegisters.Add(register);
                await db.SaveChangesAsync(Ct);
            }
            else if (register.Status != CashRegisterStatus.Active)
            {
                return Results.Conflict(new { error = "La caja MAIN está inactiva y no puede abrirse." });
            }

            var existing = await LockOpenCashSessionAsync(
                organizationId, restaurantId, branchId, register.CashRegisterId);
            if (existing is not null)
                return ExistingOpenSessionConflict(existing);

            var session = new CashSession
            {
                CashSessionId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                CashRegisterId = register.CashRegisterId,
                Status = CashSessionStatus.Open,
                OpeningAmount = request.OpeningAmount,
                OpenedAtUtc = UtcNow(),
                OpenedByUserId = tenant.UserId!.Value
            };
            db.CashSessions.Add(session);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Created(
                $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}/cash/session",
                CashSessionOpenedResponse(register, session));
        }
        catch (Exception exception) when (IsCashWriteRace(exception))
        {
            db.ChangeTracker.Clear();
            return await ResolveOpenSessionRaceAsync(organizationId, restaurantId, branchId);
        }
    }

    internal async Task<IResult> RecordCashMovementAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid cashSessionId,
        RecordCashMovementRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "cash.record_movement", http);
        if (denial is not null) return denial;
        var normalized = NormalizeCashMovement(request);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });
        var movementRequest = normalized.Value!;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var register = await LockMainCashRegisterAsync(organizationId, restaurantId, branchId);
            if (register is null) return Results.NotFound();
            var session = await LockCashSessionByIdAsync(
                organizationId, restaurantId, branchId, register.CashRegisterId, cashSessionId);
            if (session is null) return Results.NotFound();

            var existing = await LockCashMovementByIdempotencyAsync(
                organizationId, branchId, tenant.UserId!.Value, movementRequest.IdempotencyKey);
            if (existing is not null)
            {
                if (!CashMovementMatchesRequest(existing, session.CashSessionId, movementRequest))
                    return CashMovementIdempotencyConflict();

                await transaction.CommitAsync(Ct);
                return Results.Ok(ToCashMovementResponse(existing));
            }

            if (register.Status != CashRegisterStatus.Active)
                return Results.Conflict(new { error = "La caja MAIN está inactiva." });
            if (session.Status != CashSessionStatus.Open)
                return Results.Conflict(new { error = "No se pueden registrar movimientos en una sesión cerrada." });

            var movement = new CashMovement
            {
                CashMovementId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                CashSessionId = session.CashSessionId,
                Direction = movementRequest.Direction,
                ReasonCode = movementRequest.ReasonCode,
                Amount = movementRequest.Amount,
                ReasonText = movementRequest.ReasonText,
                IdempotencyKey = movementRequest.IdempotencyKey,
                OccurredAtUtc = UtcNow(),
                ActorUserId = tenant.UserId!.Value
            };
            db.CashMovements.Add(movement);
            InvalidateCashSessionVersion(session);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(ToCashMovementResponse(movement));
        }
        catch (Exception exception) when (IsCashWriteRace(exception))
        {
            db.ChangeTracker.Clear();
            return await ResolveCashMovementRaceAsync(
                organizationId, branchId, tenant.UserId!.Value, cashSessionId, movementRequest);
        }
    }

    internal async Task<IResult> CloseCashSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid cashSessionId,
        CloseCashSessionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeCashBranchAsync(
            organizationId,
            restaurantId,
            branchId,
            ["cash.close", "cash.close_with_difference"],
            http);
        if (denial is not null) return denial;
        if (!IsValidCashAmount(request.CountedAmount, allowZero: true)
            || request.ExpectedVersion is not { Length: 8 })
        {
            return Results.BadRequest(new
            {
                error = "CountedAmount debe ser COP no negativo con máximo dos decimales y ExpectedVersion debe ser rowversion base64 de 8 bytes."
            });
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var register = await LockMainCashRegisterAsync(organizationId, restaurantId, branchId);
            if (register is null) return Results.NotFound();
            var session = await LockCashSessionByIdAsync(
                organizationId, restaurantId, branchId, register.CashRegisterId, cashSessionId);
            if (session is null) return Results.NotFound();
            if (session.Status != CashSessionStatus.Open)
                return Results.Conflict(new { error = "La sesión ya está cerrada." });
            if (!CryptographicOperations.FixedTimeEquals(request.ExpectedVersion!, session.Version))
                return Results.Conflict(new { error = "La sesión cambió; consulta el saldo y vuelve a intentar." });
            if (register.Status != CashRegisterStatus.Active)
                return Results.Conflict(new { error = "La caja MAIN está inactiva." });

            var movements = await LockCashMovementsAsync(
                organizationId, restaurantId, branchId, session.CashSessionId);
            if (!TryCalculateBalance(session, movements, out var balance))
                return Results.Conflict(new { error = "El saldo esperado excede el rango monetario permitido." });

            decimal difference;
            try
            {
                difference = checked(request.CountedAmount - balance.ExpectedAmount);
            }
            catch (OverflowException)
            {
                return Results.Conflict(new { error = "La diferencia excede el rango monetario permitido." });
            }
            if (!IsRepresentableCashValue(difference))
                return Results.Conflict(new { error = "La diferencia excede el rango monetario permitido." });

            var requiredPermission = difference == 0m
                ? "cash.close"
                : "cash.close_with_difference";
            if (!await HasPermissionAsync(organizationId, branchId, requiredPermission, Principal))
                return Results.Forbid();

            var reasonCode = request.DifferenceReasonCode?.Trim();
            var reasonText = string.IsNullOrWhiteSpace(request.DifferenceReasonText)
                ? null
                : request.DifferenceReasonText.Trim();
            if (reasonText?.Length > 500)
                return Results.BadRequest(new { error = "DifferenceReasonText admite hasta 500 caracteres." });
            if (difference == 0m)
            {
                if (reasonCode is not null || reasonText is not null)
                    return Results.BadRequest(new { error = "Un cierre exacto no admite motivo de diferencia." });
            }
            else
            {
                if (reasonCode is null || !CashDifferenceReasonCodes.Contains(reasonCode))
                    return Results.BadRequest(new { error = "DifferenceReasonCode no es válido para un cierre con diferencia." });
                if (reasonCode == "OTHER" && reasonText is null)
                    return Results.BadRequest(new { error = "OTHER requiere DifferenceReasonText." });
            }

            var closedAt = UtcNow();
            session.Status = CashSessionStatus.Closed;
            session.ClosingExpectedAmount = balance.ExpectedAmount;
            session.CountedAmount = request.CountedAmount;
            session.DifferenceAmount = difference;
            session.DifferenceReasonCode = difference == 0m ? null : reasonCode;
            session.DifferenceReasonText = difference == 0m ? null : reasonText;
            session.ClosedAtUtc = closedAt;
            session.ClosedByUserId = tenant.UserId!.Value;
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(new CashSessionClosedResponse(
                session.CashSessionId,
                register.CashRegisterId,
                session.Status.ToString(),
                session.OpeningAmount,
                balance.TotalIn,
                balance.TotalOut,
                balance.ExpectedAmount,
                session.CountedAmount.Value,
                session.DifferenceAmount.Value,
                session.DifferenceReasonCode,
                session.DifferenceReasonText,
                session.ClosedAtUtc.Value,
                session.Version));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La sesión cambió durante el cierre." });
        }
        catch (Exception exception) when (IsCashWriteRace(exception))
        {
            return Results.Conflict(new { error = "La sesión o sus movimientos cambiaron durante el cierre." });
        }
    }

    private async Task<IResult?> AuthorizeCashBranchAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        IReadOnlyList<string> permissions,
        HttpContext http)
    {
        Ct = http.RequestAborted;
        Principal = http.User;
        if (tenant.UserId is null || tenant.OrganizationId != organizationId)
            return Results.Forbid();

        var scope = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.RestaurantId == restaurantId
                && branch.BranchId == branchId
            select new { BranchStatus = branch.Status, RestaurantStatus = restaurant.Status })
            .SingleOrDefaultAsync(Ct);
        if (scope is null) return Results.NotFound();

        var permitted = false;
        foreach (var permission in permissions)
        {
            if (!await HasPermissionAsync(organizationId, branchId, permission, Principal))
                continue;
            permitted = true;
            break;
        }
        if (!permitted) return Results.Forbid();
        if (scope.BranchStatus != BranchStatus.Active
            || scope.RestaurantStatus != RestaurantStatus.Active)
        {
            return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });
        }

        RestaurantId = restaurantId;
        BranchId = branchId;
        return null;
    }

    private Task<CashRegister?> LockMainCashRegisterAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId) =>
        db.CashRegisters.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.CashRegister WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND Code = N'MAIN'
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<CashSession?> LockOpenCashSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid cashRegisterId) =>
        db.CashSessions.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.CashSession WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND CashRegisterId = {cashRegisterId}
                    AND Status = 1
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<CashSession?> LockCashSessionByIdAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid cashRegisterId,
        Guid cashSessionId) =>
        db.CashSessions.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.CashSession WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND CashRegisterId = {cashRegisterId}
                    AND CashSessionId = {cashSessionId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<List<CashMovement>> LockCashMovementsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid cashSessionId) =>
        db.CashMovements.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.CashMovement WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND CashSessionId = {cashSessionId}
                ORDER BY OccurredAtUtc, CashMovementId
                """)
            .ToListAsync(Ct);

    private void InvalidateCashSessionVersion(CashSession session) =>
        db.Entry(session).Property(item => item.Status).IsModified = true;

    private Task<CashMovement?> LockCashMovementByIdempotencyAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid idempotencyKey) =>
        db.CashMovements.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.CashMovement WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND BranchId = {branchId}
                    AND ActorUserId = {actorId}
                    AND IdempotencyKey = {idempotencyKey}
                """)
            .SingleOrDefaultAsync(Ct);

    private async Task<IResult> ResolveOpenSessionRaceAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId)
    {
        var existing = await (
                from session in db.CashSessions.AsNoTracking()
                join register in db.CashRegisters.AsNoTracking()
                    on new
                    {
                        session.OrganizationId, session.RestaurantId, session.BranchId, session.CashRegisterId
                    }
                    equals new
                    {
                        register.OrganizationId, register.RestaurantId, register.BranchId, register.CashRegisterId
                    }
                where session.OrganizationId == organizationId
                    && session.RestaurantId == restaurantId
                    && session.BranchId == branchId
                    && session.Status == CashSessionStatus.Open
                    && register.Code == "MAIN"
                select session)
            .SingleOrDefaultAsync(Ct);
        return existing is not null
            ? ExistingOpenSessionConflict(existing)
            : Results.Conflict(new { error = "Otra apertura concurrente modificó la caja; vuelve a consultar." });
    }

    private async Task<IResult> ResolveCashMovementRaceAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid cashSessionId,
        NormalizedCashMovement request)
    {
        var existing = await db.CashMovements.AsNoTracking().SingleOrDefaultAsync(movement =>
            movement.OrganizationId == organizationId
            && movement.BranchId == branchId
            && movement.ActorUserId == actorId
            && movement.IdempotencyKey == request.IdempotencyKey, Ct);
        if (existing is null || !CashMovementMatchesRequest(existing, cashSessionId, request))
            return CashMovementIdempotencyConflict();
        return Results.Ok(ToCashMovementResponse(existing));
    }

    private static NormalizedCashMovementResult NormalizeCashMovement(RecordCashMovementRequest request)
    {
        var direction = request.Direction switch
        {
            "In" => CashMovementDirection.In,
            "Out" => CashMovementDirection.Out,
            _ => (CashMovementDirection?)null
        };
        var reasonCode = request.ReasonCode?.Trim();
        if (direction is null)
            return NormalizedCashMovementResult.Invalid("Direction debe ser In o Out.");
        if (reasonCode is null || !ManualCashReasonCodes.Contains(reasonCode))
            return NormalizedCashMovementResult.Invalid("ReasonCode no es una categoría manual válida.");
        if (!IsValidCashAmount(request.Amount, allowZero: false))
            return NormalizedCashMovementResult.Invalid("Amount debe ser COP positivo con máximo dos decimales.");
        if (request.IdempotencyKey == Guid.Empty)
            return NormalizedCashMovementResult.Invalid("IdempotencyKey debe ser un GUID no vacío.");

        var reasonText = string.IsNullOrWhiteSpace(request.ReasonText)
            ? null
            : request.ReasonText.Trim();
        if (reasonText?.Length > 500)
            return NormalizedCashMovementResult.Invalid("ReasonText admite hasta 500 caracteres.");
        if (reasonCode == "OTHER" && reasonText is null)
            return NormalizedCashMovementResult.Invalid("OTHER requiere ReasonText.");

        return new NormalizedCashMovementResult(
            new NormalizedCashMovement(direction.Value, reasonCode, request.Amount, reasonText,
                request.IdempotencyKey),
            null);
    }

    private static bool CashMovementMatchesRequest(
        CashMovement movement,
        Guid cashSessionId,
        NormalizedCashMovement request) =>
        movement.PaymentId is null
        && movement.CashSessionId == cashSessionId
        && movement.Direction == request.Direction
        && movement.ReasonCode == request.ReasonCode
        && movement.Amount == request.Amount
        && movement.ReasonText == request.ReasonText;

    private static bool IsValidCashAmount(decimal amount, bool allowZero) =>
        (allowZero ? amount >= 0m : amount > 0m)
        && amount <= MaximumCashAmount
        && decimal.Round(amount, 2) == amount;

    private static bool IsRepresentableCashValue(decimal amount) =>
        amount >= -MaximumCashAmount
        && amount <= MaximumCashAmount
        && decimal.Round(amount, 2) == amount;

    private static bool TryCalculateBalance(
        CashSession session,
        IReadOnlyList<CashMovement> movements,
        out CashBalance balance)
    {
        try
        {
            decimal totalIn = 0m;
            decimal totalOut = 0m;
            foreach (var movement in movements)
            {
                if (movement.Direction == CashMovementDirection.In)
                    totalIn = checked(totalIn + movement.Amount);
                else
                    totalOut = checked(totalOut + movement.Amount);
            }
            var expected = checked(session.OpeningAmount + totalIn - totalOut);
            if (!IsRepresentableCashValue(expected))
            {
                balance = default;
                return false;
            }

            balance = new CashBalance(totalIn, totalOut, expected);
            return true;
        }
        catch (OverflowException)
        {
            balance = default;
            return false;
        }
    }

    private static IResult ExistingOpenSessionConflict(CashSession session) =>
        Results.Conflict(new
        {
            error = "Ya existe una sesión abierta en la caja MAIN.",
            cashSessionId = session.CashSessionId,
            status = session.Status.ToString()
        });

    private static IResult CashMovementIdempotencyConflict() =>
        Results.Conflict(new { error = "IdempotencyKey ya fue usada con otro contenido." });

    private static bool IsCashWriteRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 or 547 };

    private static CashSessionOpenedResponse CashSessionOpenedResponse(
        CashRegister register,
        CashSession session) =>
        new(
            register.CashRegisterId,
            register.Code,
            register.Name,
            session.CashSessionId,
            session.Status.ToString(),
            session.OpeningAmount,
            DateTime.SpecifyKind(session.OpenedAtUtc, DateTimeKind.Utc),
            session.Version);

    private static CashMovementResponse ToCashMovementResponse(CashMovement movement) =>
        new(
            movement.CashMovementId,
            movement.CashSessionId,
            movement.PaymentId,
            movement.Direction.ToString(),
            movement.ReasonCode,
            movement.Amount,
            movement.ReasonText,
            movement.IdempotencyKey,
            DateTime.SpecifyKind(movement.OccurredAtUtc, DateTimeKind.Utc),
            movement.ActorUserId);

    private sealed record NormalizedCashMovement(
        CashMovementDirection Direction,
        string ReasonCode,
        decimal Amount,
        string? ReasonText,
        Guid IdempotencyKey);

    private sealed record NormalizedCashMovementResult(
        NormalizedCashMovement? Value,
        string? Error)
    {
        public static NormalizedCashMovementResult Invalid(string error) => new(null, error);
    }

    private readonly record struct CashBalance(decimal TotalIn, decimal TotalOut, decimal ExpectedAmount);
}

internal sealed record CashSessionSummaryResponse(
    Guid CashRegisterId,
    string RegisterCode,
    string RegisterName,
    Guid CashSessionId,
    string Status,
    decimal OpeningAmount,
    decimal TotalIn,
    decimal TotalOut,
    decimal ExpectedAmount,
    byte[] Version);

internal sealed record CashSessionOpenedResponse(
    Guid CashRegisterId,
    string RegisterCode,
    string RegisterName,
    Guid CashSessionId,
    string Status,
    decimal OpeningAmount,
    DateTime OpenedAtUtc,
    byte[] Version);

internal sealed record CashMovementResponse(
    Guid CashMovementId,
    Guid CashSessionId,
    Guid? PaymentId,
    string Direction,
    string ReasonCode,
    decimal Amount,
    string? ReasonText,
    Guid IdempotencyKey,
    DateTime OccurredAtUtc,
    Guid ActorUserId);

internal sealed record CashSessionClosedResponse(
    Guid CashSessionId,
    Guid CashRegisterId,
    string Status,
    decimal OpeningAmount,
    decimal TotalIn,
    decimal TotalOut,
    decimal ClosingExpectedAmount,
    decimal CountedAmount,
    decimal DifferenceAmount,
    string? DifferenceReasonCode,
    string? DifferenceReasonText,
    DateTime ClosedAtUtc,
    byte[] Version);

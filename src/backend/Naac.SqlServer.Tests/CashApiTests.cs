using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class CashApiTests(TenantFixture fixture) : IAsyncLifetime
{
    private static readonly string[] Permissions =
    [
        "cash.open", "cash.record_movement", "cash.close", "cash.close_with_difference"
    ];

    private readonly SqlServerApiFactory _factory = new(fixture.ConnectionString);
    private readonly List<string> _addedPermissions = [];
    private readonly HashSet<Guid> _cashRegisterIds = [];
    private readonly HashSet<Guid> _cashSessionIds = [];
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var role = await scope.Db.OrganizationRoles.SingleAsync(item => item.RoleId == fixture.A.RoleId);
            foreach (var permission in Permissions)
            {
                if (await scope.Db.OrganizationRolePermissions.AnyAsync(grant =>
                    grant.RoleId == role.RoleId && grant.PermissionKey == permission))
                    continue;

                scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
                {
                    RoleId = role.RoleId,
                    PermissionKey = permission
                });
                _addedPermissions.Add(permission);
            }
            await scope.Db.SaveChangesAsync();
        }

        _client = await _factory.LoginAsync(fixture.Administrator);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await using (var scope = fixture.CreateScope(fixture.A))
        {
            var cashSessionIds = _cashSessionIds.ToArray();
            scope.Db.CashMovements.RemoveRange(scope.Db.CashMovements.Where(movement =>
                movement.OrganizationId == fixture.A.OrganizationId
                && cashSessionIds.Contains(movement.CashSessionId)));
            scope.Db.CashSessions.RemoveRange(scope.Db.CashSessions.Where(session =>
                session.OrganizationId == fixture.A.OrganizationId
                && cashSessionIds.Contains(session.CashSessionId)));
            scope.Db.CashRegisters.RemoveRange(scope.Db.CashRegisters.Where(register =>
                register.OrganizationId == fixture.A.OrganizationId
                && _cashRegisterIds.Contains(register.CashRegisterId)));
            scope.Db.OrganizationRolePermissions.RemoveRange(scope.Db.OrganizationRolePermissions.Where(grant =>
                grant.RoleId == fixture.A.RoleId && _addedPermissions.Contains(grant.PermissionKey)));
            await scope.Db.SaveChangesAsync();
        }
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task CashContextReturnsOnlyBranchesCoveredByCashPermissions()
    {
        using (var response = await _client.GetAsync(
            $"/api/organizations/{fixture.A.OrganizationId}/cash/context"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var branch = json.RootElement
                .EnumerateArray()
                .SelectMany(restaurant => restaurant.GetProperty("branches").EnumerateArray())
                .Single(item => item.GetProperty("branchId").GetGuid() == fixture.A.BranchId);
            Assert.True(branch.GetProperty("canOpen").GetBoolean());
            Assert.True(branch.GetProperty("canRecordMovement").GetBoolean());
            Assert.True(branch.GetProperty("canClose").GetBoolean());
            Assert.True(branch.GetProperty("canCloseWithDifference").GetBoolean());
        }

        foreach (var permission in Permissions)
            await SetPermissionAsync(permission, granted: false);
        try
        {
            using var response = await _client.GetAsync(
                $"/api/organizations/{fixture.A.OrganizationId}/cash/context");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Assert.Empty(json.RootElement.EnumerateArray());
        }
        finally
        {
            foreach (var permission in Permissions)
                await SetPermissionAsync(permission, granted: true);
        }
    }

    [Fact]
    public async Task OpeningCreatesMainAndRepeatedOrConcurrentOpenReturnsTheExistingSession()
    {
        using (var invalidAmount = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 100.001m }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidAmount.StatusCode);
        }
        await SetPermissionAsync("cash.open", granted: false);
        try
        {
            using var forbidden = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 100m });
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("cash.open", granted: true);
        }

        using (var first = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 100.25m }))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            using var json = await JsonDocument.ParseAsync(await first.Content.ReadAsStreamAsync());
            var opened = json.RootElement;
            Assert.Equal("MAIN", opened.GetProperty("registerCode").GetString());
            Assert.Equal("Caja principal", opened.GetProperty("registerName").GetString());
            Assert.Equal("Open", opened.GetProperty("status").GetString());
            Assert.Equal(100.25m, opened.GetProperty("openingAmount").GetDecimal());
            TrackOpenedSession(opened);
        }

        var existingId = _cashSessionIds.Single();
        using (var repeated = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 500m }))
        {
            Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
            using var json = await JsonDocument.ParseAsync(await repeated.Content.ReadAsStreamAsync());
            Assert.Equal(existingId, json.RootElement.GetProperty("cashSessionId").GetGuid());
            Assert.Equal("Open", json.RootElement.GetProperty("status").GetString());
        }

        using (var current = await _client.GetAsync($"{Branch(fixture.A)}/cash/session"))
        {
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
            using var json = await JsonDocument.ParseAsync(await current.Content.ReadAsStreamAsync());
            Assert.Equal(existingId, json.RootElement.GetProperty("cashSessionId").GetGuid());
            Assert.Equal(100.25m, json.RootElement.GetProperty("expectedAmount").GetDecimal());
        }

        await using var verify = fixture.CreateScope(fixture.A);
        Assert.Equal(1, await verify.Db.CashRegisters.CountAsync(register =>
            register.OrganizationId == fixture.A.OrganizationId
            && register.BranchId == fixture.A.BranchId
            && register.Code == "MAIN"));
        Assert.Equal(1, await verify.Db.CashSessions.CountAsync(session =>
            session.OrganizationId == fixture.A.OrganizationId
            && session.BranchId == fixture.A.BranchId
            && session.Status == CashSessionStatus.Open));
    }

    [Fact]
    public async Task ConcurrentOpenRequestsCreateOnlyOneOpenSession()
    {
        var requests = await Task.WhenAll(
            _client.PostAsJsonAsync($"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 0m }),
            _client.PostAsJsonAsync($"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = 20m }));
        try
        {
            Assert.Single(requests, response => response.StatusCode == HttpStatusCode.Created);
            var conflict = Assert.Single(requests, response => response.StatusCode == HttpStatusCode.Conflict);
            using var conflictJson = await JsonDocument.ParseAsync(await conflict.Content.ReadAsStreamAsync());
            var sessionId = conflictJson.RootElement.GetProperty("cashSessionId").GetGuid();
            _cashSessionIds.Add(sessionId);
            await using var verify = fixture.CreateScope(fixture.A);
            var session = await verify.Db.CashSessions.AsNoTracking().SingleAsync(item =>
                item.CashSessionId == sessionId);
            _cashRegisterIds.Add(session.CashRegisterId);
            Assert.Equal(CashSessionStatus.Open, session.Status);
            Assert.Equal(1, await verify.Db.CashSessions.CountAsync(item =>
                item.OrganizationId == fixture.A.OrganizationId
                && item.BranchId == fixture.A.BranchId
                && item.Status == CashSessionStatus.Open));
        }
        finally
        {
            foreach (var response in requests)
                response.Dispose();
        }
    }

    [Fact]
    public async Task ManualMovementsAreValidatedIdempotentAndIncludedInExpectedBalance()
    {
        var (registerId, sessionId, version) = await OpenCashSessionAsync(100.25m);
        var firstKey = Guid.NewGuid();
        var inbound = new
        {
            direction = "In",
            reasonCode = "CASH_IN",
            amount = 10m,
            reasonText = (string?)null,
            idempotencyKey = firstKey
        };
        await SetPermissionAsync("cash.record_movement", granted: false);
        try
        {
            using var forbidden = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements", inbound);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("cash.record_movement", granted: true);
        }

        Guid movementId;
        using (var response = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements", inbound))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            movementId = json.RootElement.GetProperty("cashMovementId").GetGuid();
        }
        using (var replay = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements", inbound))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var json = await JsonDocument.ParseAsync(await replay.Content.ReadAsStreamAsync());
            Assert.Equal(movementId, json.RootElement.GetProperty("cashMovementId").GetGuid());
        }
        using (var mismatch = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements",
            new
            {
                direction = "Out",
                reasonCode = "CASH_IN",
                amount = 10m,
                reasonText = (string?)null,
                idempotencyKey = firstKey
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        }

        var secondKey = Guid.NewGuid();
        using (var outbound = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements",
            new
            {
                direction = "Out",
                reasonCode = "PETTY_CASH_EXPENSE",
                amount = 3m,
                reasonText = "  Supplies ",
                idempotencyKey = secondKey
            }))
        {
            Assert.Equal(HttpStatusCode.OK, outbound.StatusCode);
        }

        var invalidRequests = new object[]
        {
            new { direction = "In", reasonCode = "CASH_IN", amount = 0m, reasonText = (string?)null, idempotencyKey = Guid.NewGuid() },
            new { direction = "In", reasonCode = "SALE_PAYMENT", amount = 1m, reasonText = (string?)null, idempotencyKey = Guid.NewGuid() },
            new { direction = "In", reasonCode = "OTHER", amount = 1m, reasonText = " ", idempotencyKey = Guid.NewGuid() },
            new { direction = "In", reasonCode = "CASH_IN", amount = 1.001m, reasonText = (string?)null, idempotencyKey = Guid.NewGuid() }
        };
        foreach (var invalid in invalidRequests)
        {
            using var response = await _client.PostAsJsonAsync(
                $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        byte[] versionAfterMovements;
        await using (var verify = fixture.CreateScope(fixture.A))
        {
            var savedOutbound = await verify.Db.CashMovements.AsNoTracking().SingleAsync(item =>
                item.CashSessionId == sessionId && item.IdempotencyKey == secondKey);
            Assert.Equal("Supplies", savedOutbound.ReasonText);
            Assert.Equal(CashMovementDirection.Out, savedOutbound.Direction);
            versionAfterMovements = await verify.Db.CashSessions.AsNoTracking()
                .Where(item => item.CashSessionId == sessionId)
                .Select(item => item.Version)
                .SingleAsync();
        }
        Assert.NotEqual(version, versionAfterMovements);

        using (var staleClose = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/close",
            new
            {
                countedAmount = 107.25m,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = version
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, staleClose.StatusCode);
        }

        using var refreshed = await _client.GetAsync($"{Branch(fixture.A)}/cash/session");
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        using var refreshedJson = await JsonDocument.ParseAsync(await refreshed.Content.ReadAsStreamAsync());
        Assert.Equal(registerId, refreshedJson.RootElement.GetProperty("cashRegisterId").GetGuid());
        Assert.Equal(10m, refreshedJson.RootElement.GetProperty("totalIn").GetDecimal());
        Assert.Equal(3m, refreshedJson.RootElement.GetProperty("totalOut").GetDecimal());
        Assert.Equal(107.25m, refreshedJson.RootElement.GetProperty("expectedAmount").GetDecimal());
        var currentVersion = refreshedJson.RootElement.GetProperty("version").GetBytesFromBase64();
        Assert.Equal(versionAfterMovements, currentVersion);

        using var close = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/close",
            new
            {
                countedAmount = 107.25m,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = currentVersion
            });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using var closedJson = await JsonDocument.ParseAsync(await close.Content.ReadAsStreamAsync());
        Assert.Equal(107.25m, closedJson.RootElement.GetProperty("closingExpectedAmount").GetDecimal());
    }

    [Fact]
    public async Task CloseValidatesPermissionsVersionAndDifferenceReasonAndNeverReopens()
    {
        var (registerId, sessionId, version) = await OpenCashSessionAsync(20m);
        using (var inbound = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements",
            new
            {
                direction = "In",
                reasonCode = "CHANGE_FUND",
                amount = 5m,
                reasonText = (string?)null,
                idempotencyKey = Guid.NewGuid()
            }))
        {
            Assert.Equal(HttpStatusCode.OK, inbound.StatusCode);
        }

        byte[] currentVersion;
        using (var summary = await _client.GetAsync($"{Branch(fixture.A)}/cash/session"))
        {
            Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
            using var json = await JsonDocument.ParseAsync(await summary.Content.ReadAsStreamAsync());
            currentVersion = json.RootElement.GetProperty("version").GetBytesFromBase64();
            Assert.NotEqual(version, currentVersion);
        }
        var closeUrl = $"{Branch(fixture.A)}/cash/sessions/{sessionId}/close";
        var exactRequest = new
        {
            countedAmount = 25m,
            differenceReasonCode = (string?)null,
            differenceReasonText = (string?)null,
            expectedVersion = currentVersion
        };
        await SetPermissionAsync("cash.close", granted: false);
        try
        {
            using var forbidden = await _client.PostAsJsonAsync(closeUrl, exactRequest);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("cash.close", granted: true);
        }

        using (var stale = await _client.PostAsJsonAsync(
            closeUrl,
            new
            {
                countedAmount = 25m,
                differenceReasonCode = (string?)null,
                differenceReasonText = (string?)null,
                expectedVersion = version
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        using (var exact = await _client.PostAsJsonAsync(closeUrl, exactRequest))
        {
            Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
            using var json = await JsonDocument.ParseAsync(await exact.Content.ReadAsStreamAsync());
            Assert.Equal(registerId, json.RootElement.GetProperty("cashRegisterId").GetGuid());
            Assert.Equal(25m, json.RootElement.GetProperty("closingExpectedAmount").GetDecimal());
            Assert.Equal(25m, json.RootElement.GetProperty("countedAmount").GetDecimal());
            Assert.Equal(0m, json.RootElement.GetProperty("differenceAmount").GetDecimal());
        }

        using (var repeated = await _client.PostAsJsonAsync(closeUrl, exactRequest))
        {
            Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        }
        using (var movementAfterClose = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/{sessionId}/movements",
            new
            {
                direction = "In",
                reasonCode = "CASH_IN",
                amount = 2m,
                reasonText = (string?)null,
                idempotencyKey = Guid.NewGuid()
            }))
        {
            Assert.Equal(HttpStatusCode.Conflict, movementAfterClose.StatusCode);
        }

        var (secondRegisterId, secondSessionId, secondVersion) = await OpenCashSessionAsync(10m);
        Assert.Equal(registerId, secondRegisterId);
        var secondCloseUrl = $"{Branch(fixture.A)}/cash/sessions/{secondSessionId}/close";
        var differenceRequest = new
        {
            countedAmount = 8m,
            differenceReasonCode = "OTHER",
            differenceReasonText = "Cash short",
            expectedVersion = secondVersion
        };
        await SetPermissionAsync("cash.close_with_difference", granted: false);
        try
        {
            using var forbidden = await _client.PostAsJsonAsync(secondCloseUrl, differenceRequest);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        finally
        {
            await SetPermissionAsync("cash.close_with_difference", granted: true);
        }
        using (var missingText = await _client.PostAsJsonAsync(
            secondCloseUrl,
            new
            {
                countedAmount = 8m,
                differenceReasonCode = "OTHER",
                differenceReasonText = (string?)null,
                expectedVersion = secondVersion
            }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingText.StatusCode);
        }
        using (var difference = await _client.PostAsJsonAsync(secondCloseUrl, differenceRequest))
        {
            Assert.Equal(HttpStatusCode.OK, difference.StatusCode);
            using var json = await JsonDocument.ParseAsync(await difference.Content.ReadAsStreamAsync());
            Assert.Equal(-2m, json.RootElement.GetProperty("differenceAmount").GetDecimal());
            Assert.Equal("OTHER", json.RootElement.GetProperty("differenceReasonCode").GetString());
            Assert.Equal("Cash short", json.RootElement.GetProperty("differenceReasonText").GetString());
        }
    }

    private async Task<(Guid RegisterId, Guid SessionId, byte[] Version)> OpenCashSessionAsync(decimal amount)
    {
        using var response = await _client.PostAsJsonAsync(
            $"{Branch(fixture.A)}/cash/sessions/open", new { openingAmount = amount });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = json.RootElement;
        var registerId = root.GetProperty("cashRegisterId").GetGuid();
        var sessionId = root.GetProperty("cashSessionId").GetGuid();
        _cashRegisterIds.Add(registerId);
        _cashSessionIds.Add(sessionId);
        return (registerId, sessionId, root.GetProperty("version").GetBytesFromBase64());
    }

    private void TrackOpenedSession(JsonElement opened)
    {
        _cashRegisterIds.Add(opened.GetProperty("cashRegisterId").GetGuid());
        _cashSessionIds.Add(opened.GetProperty("cashSessionId").GetGuid());
    }

    private async Task SetPermissionAsync(string permissionKey, bool granted)
    {
        await using var scope = fixture.CreateScope(fixture.A);
        var existing = await scope.Db.OrganizationRolePermissions.SingleOrDefaultAsync(grant =>
            grant.RoleId == fixture.A.RoleId && grant.PermissionKey == permissionKey);
        if (granted && existing is null)
        {
            scope.Db.OrganizationRolePermissions.Add(new OrganizationRolePermission
            {
                RoleId = fixture.A.RoleId,
                PermissionKey = permissionKey
            });
        }
        else if (!granted && existing is not null)
        {
            scope.Db.OrganizationRolePermissions.Remove(existing);
        }
        await scope.Db.SaveChangesAsync();
    }

    private static string Branch(SeededTenant tenant) =>
        $"/api/organizations/{tenant.OrganizationId}/restaurants/{tenant.RestaurantId}/branches/{tenant.BranchId}";
}

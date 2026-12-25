using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;
using static System.Net.HttpStatusCode;

namespace Naac.SqlServer.Tests;

public sealed partial class InventoryApiTests
{
    private string Stock => BranchUrl(B.RestaurantId, B.BranchId);
    private string BranchUrl(Guid restaurant, Guid branch) =>
        $"{Root}/restaurants/{restaurant}/branches/{branch}/inventory";
    private string Destination(Branch branch) => BranchUrl(branch.RestaurantId, branch.BranchId);
    private string Moves => $"{Stock}/movements";
    private string Transfers => $"{Stock}/transfers";

    private async Task<Branch> NewBranch(bool separateRestaurant = true)
    {
        await using var scope = _fixture.CreateScope(B);
        var restaurantId = B.RestaurantId;
        if (separateRestaurant)
        {
            var restaurant = new Restaurant { OrganizationId = B.OrganizationId, Name = "Other" };
            scope.Db.Restaurants.Add(restaurant);
            await scope.Db.SaveChangesAsync();
            restaurantId = restaurant.RestaurantId;
        }
        var branch = new Branch
        {
            OrganizationId = B.OrganizationId, RestaurantId = restaurantId, Name = "Other",
            Address = "Test", CityId = _fixture.CityId
        };
        scope.Db.Branches.Add(branch);
        await scope.Db.SaveChangesAsync();
        return branch;
    }

    private object Move(Guid inventoryItemId, decimal quantity = 10m, string movementType = "InitialStock",
        string direction = "Inbound", string reasonCode = "INITIAL_STOCK", string? reasonText = null,
        string unit = "G", Guid? key = null) => new
    {
        inventoryItemId, quantity, movementType, direction, reasonCode, reasonText,
        unitOfMeasureId = _units[unit], idempotencyKey = key ?? Guid.NewGuid()
    };

    private static object Requested(Guid inventoryItemId, decimal requestedBaseQuantity) =>
        new { inventoryItemId, requestedBaseQuantity };
    private static object Transfer(Guid destinationBranchId, params object[] lines) =>
        new { destinationBranchId, reasonCode = "RESTOCK", lines };
    private static Guid TransferId(JsonElement t) => t.GetProperty("inventoryTransferId").GetGuid();
    private static object Token(JsonElement t) => new { expectedVersion = Version(t) };
    private static object Received(JsonElement line, decimal receivedBaseQuantity, string? discrepancyCode = null) =>
        new { inventoryTransferLineId = line.GetProperty("inventoryTransferLineId").GetGuid(), receivedBaseQuantity, discrepancyCode };

    [Fact]
    public async Task TransferOperatorCanReadParticipatingTransfersWithoutReadingBalancesOrLedger()
    {
        var item = await CreateItem();
        var destination = await NewBranch();
        var draft = await Success(_client.PostAsJsonAsync(Transfers, Transfer(destination.BranchId, Requested(item, 1))));
        var id = TransferId(draft);
        using var member = await GrantBranchInventoryAsync(MembershipRoleScopeType.Branch,
            "inventory.record_movement", branchId: B.BranchId);

        var list = await Success(member.GetAsync(Transfers));
        Assert.Equal(id, Assert.Single(list.GetProperty("items").EnumerateArray())
            .GetProperty("inventoryTransferId").GetGuid());
        var detail = await Success(member.GetAsync($"{Transfers}/{id}"));
        Assert.Equal(id, detail.GetProperty("transfer").GetProperty("inventoryTransferId").GetGuid());
        Assert.Single(detail.GetProperty("lines").EnumerateArray());
        await Expect(Forbidden, member.GetAsync($"{Stock}/balances"));
        await Expect(Forbidden, member.GetAsync($"{Stock}/items/{item}/movements"));
        await Expect(Forbidden, member.GetAsync(Items));
        await Expect(Forbidden, member.PostAsJsonAsync($"{Transfers}/{id}/dispatch", Token(draft)));
        await Expect(Forbidden, member.GetAsync($"/api/organizations/{_fixture.A.OrganizationId}/restaurants/{_fixture.A.RestaurantId}/branches/{_fixture.A.BranchId}/inventory/transfers"));
        await Expect(NotFound, member.GetAsync(BranchUrl(destination.RestaurantId, B.BranchId) + "/transfers"));

        var sibling = await NewBranch(false);
        await Expect(NotFound, _client.GetAsync($"{BranchUrl(B.RestaurantId, sibling.BranchId)}/transfers/{id}"));
    }

    [Fact]
    public async Task TransferReadOnlyCanInspectTransfersButCannotChangeThem()
    {
        var item = await CreateItem();
        var destination = await NewBranch();
        var draft = await Success(_client.PostAsJsonAsync(Transfers, Transfer(destination.BranchId, Requested(item, 1))));
        var id = TransferId(draft);
        await using (var scope = _fixture.CreateScope(B))
        {
            await scope.Db.OrganizationRolePermissions
                .Where(p => p.RoleId == B.RoleId &&
                    (p.PermissionKey == "inventory.read" || p.PermissionKey == "inventory.record_movement" ||
                     p.PermissionKey == "recipes.manage"))
                .ExecuteDeleteAsync();
            scope.Db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "inventory.read" });
            scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(
                MembershipRoleScopeType.Branch, branchId: B.BranchId));
            scope.Db.MembershipRoleAssignments.Add(InventoryAssignment(
                MembershipRoleScopeType.Branch, branchId: destination.BranchId));
            await scope.Db.SaveChangesAsync();
        }
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        var list = await Success(member.GetAsync(Transfers));
        Assert.Equal(id, Assert.Single(list.GetProperty("items").EnumerateArray())
            .GetProperty("inventoryTransferId").GetGuid());
        var detail = await Success(member.GetAsync($"{Transfers}/{id}"));
        var version = Version(detail.GetProperty("transfer"));
        var lines = detail.GetProperty("lines").EnumerateArray()
            .Select(line => Requested(line.GetProperty("inventoryItemId").GetGuid(), 2)).ToArray();
        await Expect(Forbidden, member.PutAsJsonAsync($"{Transfers}/{id}/lines", new { expectedVersion = version, lines }));
        await Expect(Forbidden, member.PostAsJsonAsync($"{Transfers}/{id}/cancel", new { expectedVersion = version }));
        await Expect(Forbidden, member.PostAsJsonAsync($"{Transfers}/{id}/dispatch", new { expectedVersion = version }));
        await Expect(Forbidden, member.PostAsJsonAsync($"{Destination(destination)}/transfers/{id}/receive",
            new { expectedVersion = version, lines = Array.Empty<object>() }));
        await Expect(Forbidden, member.PostAsJsonAsync(Transfers, Transfer(destination.BranchId, Requested(item, 1))));
    }

    private async Task AssertBalance(string branch, Guid item, decimal expected)
    {
        var rows = await Success(_client.GetAsync($"{branch}/balances"));
        var row = Assert.Single(rows.EnumerateArray(), r => r.GetProperty("inventoryItemId").GetGuid() == item);
        Assert.Equal(expected, row.GetProperty("onHandBaseQuantity").GetDecimal());
        Assert.Equal(expected, row.GetProperty("availableBaseQuantity").GetDecimal());
        var ledger = await Success(_client.GetAsync($"{branch}/items/{item}/movements"));
        Assert.Equal(expected, ledger.GetProperty("items").EnumerateArray().Sum(m =>
            m.GetProperty("baseQuantity").GetDecimal() * (m.GetProperty("direction").GetString() == "Inbound" ? 1 : -1)));
    }

    [Theory]
    [InlineData(MembershipRoleScopeType.Organization)]
    [InlineData(MembershipRoleScopeType.Restaurant)]
    [InlineData(MembershipRoleScopeType.Branch)]
    public async Task StockScopeIsRecheckedForBothBranches(MembershipRoleScopeType kind)
    {
        var item = await CreateItem();
        var other = await NewBranch();
        var sibling = await NewBranch(false);
        var request = Transfer(other.BranchId, Requested(item, 1));
        using var anonymous = _factory.CreateHttpsClient();
        await Expect(Unauthorized, anonymous.GetAsync($"{Stock}/balances"));
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        await Expect(Forbidden, member.GetAsync(Transfers));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        db.MembershipRoleAssignments.Add(new()
        {
            OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
            ScopeType = kind, BranchId = kind == MembershipRoleScopeType.Branch ? B.BranchId : null,
            RestaurantId = kind == MembershipRoleScopeType.Restaurant ? B.RestaurantId : null
        });
        await db.SaveChangesAsync();
        await Success(member.GetAsync($"{Stock}/balances"));
        await Success(member.PostAsJsonAsync(Moves, Move(item)));
        await Expect(kind == MembershipRoleScopeType.Branch ? Forbidden : OK, member.GetAsync($"{Destination(sibling)}/balances"));
        await Expect(NotFound, member.GetAsync($"{BranchUrl(B.RestaurantId, other.BranchId)}/balances"));
        await Expect(NotFound, member.PostAsJsonAsync(Transfers, Transfer(_fixture.A.BranchId, Requested(item, 1))));
        await Expect(NotFound, member.GetAsync($"{BranchUrl(_fixture.A.RestaurantId, _fixture.A.BranchId)}/transfers"));
        if (kind != MembershipRoleScopeType.Organization)
            await Expect(Forbidden, member.PostAsJsonAsync(Transfers, request));
        var draft = await Success(_client.PostAsJsonAsync(Transfers, request));
        var url = $"{Transfers}/{TransferId(draft)}";
        await Success(member.GetAsync(url));
        await Expect(NotFound, _client.GetAsync($"{Destination(sibling)}/transfers/{TransferId(draft)}"));
        if (kind != MembershipRoleScopeType.Organization)
        {
            await Expect(Forbidden, member.PostAsJsonAsync($"{url}/cancel", Token(draft)));
            await Expect(Forbidden, member.PostAsJsonAsync($"{url}/dispatch", Token(draft)));
            await Expect(Forbidden, member.PutAsJsonAsync($"{url}/lines",
                new { expectedVersion = Version(draft), lines = new[] { Requested(item, 2) } }));
        }
        else
        {
            await Success(member.PostAsJsonAsync($"{url}/dispatch", Token(draft)));
        }
        await db.OrganizationMemberships.Where(m => m.MembershipId == B.OtherMembershipId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, OrganizationMembershipStatus.Suspended));
        await Expect(Forbidden, member.GetAsync(url));
    }

    [Fact]
    public async Task StockReceiptRechecksSourcePermissionAndDestinationActivity()
    {
        var destination = await NewBranch();
        var item = await CreateItem();
        await Success(_client.PostAsJsonAsync(Moves, Move(item)));
        var draft = await Success(_client.PostAsJsonAsync(Transfers, Transfer(destination.BranchId, Requested(item, 1))));
        var transit = await Success(_client.PostAsJsonAsync($"{Transfers}/{TransferId(draft)}/dispatch", Token(draft)));
        var url = $"{Destination(destination)}/transfers/{TransferId(draft)}";
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        db.MembershipRoleAssignments.Add(new()
        {
            OrganizationId = B.OrganizationId, MembershipId = B.OtherMembershipId, RoleId = B.RoleId,
            ScopeType = MembershipRoleScopeType.Branch, BranchId = destination.BranchId
        });
        await db.SaveChangesAsync();
        using var member = await _factory.LoginAsync(_fixture.MemberOfB);
        var detail = await Success(member.GetAsync(url));
        var request = new { expectedVersion = Version(transit), lines = new[] { Received(detail.GetProperty("lines")[0], 1) } };
        await Expect(Forbidden, member.PostAsJsonAsync($"{url}/receive", request));
        await db.Branches.Where(b => b.BranchId == destination.BranchId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BranchStatus.Inactive));
        await Expect(Conflict, _client.PostAsJsonAsync($"{url}/receive", request));
        Assert.Equal(InventoryTransferStatus.InTransit, (await db.InventoryTransfers.SingleAsync()).Status);
        Assert.False(await db.InventoryBalances.AnyAsync(b => b.BranchId == destination.BranchId));
    }

    [Fact]
    public async Task StockConversionReplayAndPaginationPreserveNetBalance()
    {
        var item = await CreateItem();
        var another = await CreateItem();
        var other = await NewBranch();
        await AssertBalance(Stock, item, 0);
        var url = $"{Items}/{item}/units";
        await Success(_client.PostAsJsonAsync(url, new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 1.5m }));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(another, unit: "KG")));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(item, unit: "ML")));
        var key = Guid.NewGuid();
        var initial = Move(item, 1.000001m, unit: "KG", key: key);
        var first = await Success(_client.PostAsJsonAsync(Moves, initial));
        Assert.Equal(1.500002m, first.GetProperty("baseQuantity").GetDecimal());
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(item)));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(item, key: key)));
        await Expect(Conflict, _client.PostAsJsonAsync($"{Destination(other)}/movements", initial));
        await Success(_client.PostAsJsonAsync(Moves, Move(item, 2, "PurchaseReceipt", "Inbound", "PURCHASE_RECEIPT")));
        await Success(_client.PostAsJsonAsync(Moves, Move(item, 1, "Damage", "Outbound", "DAMAGE", "Broken")));
        await Success(_client.PutAsJsonAsync($"{url}/{_units["KG"]}", new { baseQuantityPerUnit = 1.5m, isActive = false }));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(item, 1, "PurchaseReceipt", "Inbound", "PURCHASE_RECEIPT", unit: "KG")));
        Assert.Equal(first.GetRawText(), (await Success(_client.PostAsJsonAsync(Moves, initial))).GetRawText());
        await AssertBalance(Stock, item, 2.500002m);
        await AssertBalance(Destination(other), item, 0);
        var ledger = $"{Stock}/items/{item}/movements";
        var page = await Success(_client.GetAsync($"{ledger}?limit=1"));
        var next = await Success(_client.GetAsync($"{ledger}?cursor={page.GetProperty("nextCursor").GetGuid()}"));
        Assert.Equal(2, next.GetProperty("items").GetArrayLength());
        Assert.Equal(first.GetRawText(), next.GetProperty("items")[1].GetRawText());
        var filtered = await Success(_client.GetAsync($"{ledger}?to=2000-01-01T00:00:00Z"));
        Assert.Empty(filtered.GetProperty("items").EnumerateArray());
        await Expect(BadRequest, _client.GetAsync($"{ledger}?limit=101"));
        await Expect(BadRequest, _client.GetAsync($"{ledger}?from=2026-01-01T00:00:00Z&to=2020-01-01T00:00:00Z"));
        await using var scope = _fixture.CreateScope(B);
        Assert.Equal(3, await scope.Db.OrganizationAuditEvents.CountAsync(e => e.ActionCode == "inventory.movement.recorded"));
    }

    [Fact]
    public async Task StockRejectsReservedTypesInvalidAmountsAndCorrectionsWithoutBothGrants()
    {
        var id = await CreateItem();
        foreach (var request in new[]
        {
            Move(id, 0), Move(id, -1), Move(id, 0.0000001m), Move(id, direction: "Outbound"),
            Move(id, reasonCode: "OTHER"), Move(id, key: Guid.Empty),
            Move(id, 1, "SaleConsumption", "Outbound", "SALE_CONSUMPTION"),
            Move(id, 1, "TransferIn", "Inbound", "TRANSFER_IN"), Move(id, 1, "TransferOut", "Outbound", "TRANSFER_OUT"),
            Move(id, 1, "Damage", "Outbound", "DAMAGE"), Move(id, 1, "Other", "Inbound", "OTHER", " "),
            Move(id, 1, "SupplierReturn", "Inbound", "SUPPLIER_RETURN", "Return"),
            Move(id, 1, "WasteSpoilage", "Outbound", "WASTE_SPOILAGE")
        }) await Expect(BadRequest, _client.PostAsJsonAsync(Moves, request));
        await Success(_client.PostAsJsonAsync($"{Items}/{id}/units",
            new { unitOfMeasureId = _units["KG"], baseQuantityPerUnit = 0.000000001m }));
        await Expect(BadRequest, _client.PostAsJsonAsync(Moves, Move(id, 1, unit: "KG")));
        var correction = Move(id, 2, "CountCorrection", "Inbound", "COUNT_CORRECTION", "Count");
        await Expect(Forbidden, _client.PostAsJsonAsync(Moves, correction));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        db.OrganizationRolePermissions.Add(new() { RoleId = B.RoleId, PermissionKey = "inventory.adjust" });
        await db.SaveChangesAsync();
        await Success(_client.PostAsJsonAsync(Moves, correction));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(id)));
        await db.OrganizationRolePermissions.Where(p => p.RoleId == B.RoleId && p.PermissionKey == "inventory.record_movement")
            .ExecuteDeleteAsync();
        await Expect(Forbidden, _client.PostAsJsonAsync(Moves, correction));
        await AssertBalance(Stock, id, 2);
    }

    [Fact]
    public async Task StockInactiveUnitsAndForgedActorCannotInitializeBalances()
    {
        var id = await CreateItem();
        await Expect(BadRequest, _client.PostAsJsonAsync(Moves, new
        {
            inventoryItemId = id, movementType = "InitialStock", direction = "Inbound", quantity = 1,
            unitOfMeasureId = _units["G"], reasonCode = "INITIAL_STOCK", idempotencyKey = Guid.NewGuid(),
            actorUserId = _fixture.MemberOfB.Id
        }));
        await Success(_client.PutAsJsonAsync($"{Items}/{id}", Edit(false)));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(id)));
        Assert.Empty((await Success(_client.GetAsync($"{Stock}/balances"))).EnumerateArray());
        await Success(_client.PutAsJsonAsync($"{Items}/{id}", Edit()));
        await using var scope = _fixture.CreateScope(B);
        await scope.Db.UnitsOfMeasure.Where(u => u.Code == "G")
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, InventoryStatus.Inactive));
        await Expect(Conflict, _client.PostAsJsonAsync(Moves, Move(id)));
        Assert.Empty(scope.Db.InventoryBalances);
        Assert.Empty(scope.Db.InventoryMovements);
    }

    [Fact]
    public async Task StockConcurrentRetriesAndCompetingExitsNeverOverdraw()
    {
        var item = await CreateItem();
        var initial = Move(item);
        var retries = await Task.WhenAll(Success(_client.PostAsJsonAsync(Moves, initial)), Success(_client.PostAsJsonAsync(Moves, initial)));
        Assert.Equal(retries[0].GetRawText(), retries[1].GetRawText());
        Task<HttpResponseMessage> Exit() => _client.PostAsJsonAsync(Moves,
            Move(item, 7, "ProductionConsumption", "Outbound", "PRODUCTION_CONSUMPTION"));
        var results = await Task.WhenAll(Exit(), Exit());
        Assert.Equal([OK, Conflict], results.Select(r => r.StatusCode).Order());
        await AssertBalance(Stock, item, 3);
    }

    [Fact]
    public async Task StockDraftEditAndCancelConsumeVersionsWithoutMovements()
    {
        var item = await CreateItem();
        var other = await NewBranch();
        var line = Requested(item, 2);
        await Expect(BadRequest, _client.PostAsJsonAsync(Transfers, Transfer(B.BranchId, line)));
        await Expect(BadRequest, _client.PostAsJsonAsync(Transfers, Transfer(other.BranchId, line, line)));
        var draft = await Success(_client.PostAsJsonAsync(Transfers, Transfer(other.BranchId, line)));
        var url = $"{Transfers}/{TransferId(draft)}";
        var edited = await Success(_client.PutAsJsonAsync($"{url}/lines",
            new { expectedVersion = Version(draft), lines = new[] { Requested(item, 5) } }));
        Assert.NotEqual(Version(draft), Version(edited));
        await Expect(Conflict, _client.PostAsJsonAsync($"{url}/cancel", Token(draft)));
        var cancelled = await Success(_client.PostAsJsonAsync($"{url}/cancel", Token(edited)));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        await Expect(Conflict, _client.PostAsJsonAsync($"{url}/dispatch", Token(cancelled)));
        var detail = await Success(_client.GetAsync(url));
        Assert.Equal(2, detail.GetProperty("history").GetArrayLength());
        Assert.Equal(5, detail.GetProperty("lines")[0].GetProperty("requestedBaseQuantity").GetDecimal());
        await Success(_client.PostAsJsonAsync(Transfers, Transfer(other.BranchId, line)));
        var first = await Success(_client.GetAsync($"{Transfers}?limit=1"));
        var last = await Success(_client.GetAsync($"{Transfers}?cursor={first.GetProperty("nextCursor").GetGuid()}"));
        Assert.Equal(TransferId(draft), TransferId(Assert.Single(last.GetProperty("items").EnumerateArray())));
        await using var scope = _fixture.CreateScope(B);
        Assert.Empty(scope.Db.InventoryMovements);
        Assert.Empty(scope.Db.InventoryBalances);
    }

    [Fact]
    public async Task StockDispatchAndReceiptAreAtomicAcrossRestaurants()
    {
        var other = await NewBranch();
        var item = await CreateItem();
        var second = await CreateItem();
        await Success(_client.PostAsJsonAsync(Moves, Move(item)));
        var draft = await Success(_client.PostAsJsonAsync(Transfers,
            Transfer(other.BranchId, Requested(item, 8), Requested(second, 4))));
        var url = $"{Transfers}/{TransferId(draft)}";
        var destination = $"{Destination(other)}/transfers/{TransferId(draft)}";
        Task<HttpResponseMessage> Dispatch() => _client.PostAsJsonAsync($"{url}/dispatch", Token(draft));
        await Expect(Conflict, Dispatch());
        await AssertBalance(Stock, item, 10);
        await Success(_client.PostAsJsonAsync(Moves, Move(second)));
        var responses = await Task.WhenAll(Dispatch(), Dispatch());
        Assert.Equal([OK, Conflict], responses.Select(r => r.StatusCode).Order());
        await AssertBalance(Stock, item, 2);
        await AssertBalance(Stock, second, 6);
        var detail = await Success(_client.GetAsync(destination));
        var transit = detail.GetProperty("transfer");
        await Expect(Conflict, _client.PostAsJsonAsync($"{url}/cancel", Token(transit)));
        await Expect(Conflict, _client.PutAsJsonAsync($"{url}/lines", new { expectedVersion = Version(transit), lines = new[] { Requested(item, 1) } }));
        var lines = detail.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("inventoryItemId").GetGuid());
        var zero = Received(lines[second], 0, "SHORTAGE");
        var partial = Received(lines[item], 6, "DAMAGE");
        Task<HttpResponseMessage> Receive(params object[] rows) => _client.PostAsJsonAsync($"{destination}/receive",
            new { expectedVersion = Version(transit), lines = rows });
        await Expect(NotFound, _client.PostAsJsonAsync($"{url}/receive", new { expectedVersion = Version(transit), lines = new[] { partial, zero } }));
        await Expect(BadRequest, Receive(partial));
        await Expect(BadRequest, Receive(partial, partial));
        await Expect(BadRequest, Receive(partial, Received(lines[second], 0)));
        await Expect(BadRequest, Receive(partial, Received(lines[second], 0, "OTHER")));
        await AssertBalance(Destination(other), item, 0);
        var received = await Task.WhenAll(Receive(partial, zero), Receive(partial, zero));
        Assert.Equal([OK, Conflict], received.Select(r => r.StatusCode).Order());
        await AssertBalance(Destination(other), item, 6);
        await AssertBalance(Destination(other), second, 0);
        await AssertBalance(Stock, item, 2);
        var final = await Success(_client.GetAsync(url));
        Assert.Equal(["Draft", "InTransit", "Received"], final.GetProperty("history").EnumerateArray()
            .Select(h => h.GetProperty("toStatus").GetString()));
        await using var scope = _fixture.CreateScope(B);
        var db = scope.Db;
        var inbound = await db.InventoryMovements.SingleAsync(m => m.MovementType == InventoryMovementType.TransferIn);
        Assert.Equal(lines[item].GetProperty("inventoryTransferLineId").GetGuid(), inbound.InventoryTransferLineId);
        Assert.Equal(2, await db.InventoryMovements.CountAsync(m => m.MovementType == InventoryMovementType.TransferOut));
        Assert.Equal(5, await db.InventoryMovements.Select(m => m.IdempotencyKey).Distinct().CountAsync());
        Assert.Equal(1, await db.OrganizationAuditEvents.CountAsync(e => e.ActionCode == "inventory.transfer.received"));
        var missing = await db.InventoryTransferLines.SingleAsync(l => l.InventoryItemId == second);
        Assert.Equal(4m, missing.DispatchedBaseQuantity);
        Assert.Equal(0m, missing.ReceivedBaseQuantity);
        Assert.Equal("SHORTAGE", missing.DiscrepancyCode);
    }

    [Fact]
    public async Task StockFailuresAfterAuditRollBackEveryWrite()
    {
        var other = await NewBranch();
        var id = await CreateItem();
        var failure = new OrganizationManagementTests.FailAfterAudit();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.ConfigureDbContext<NaacDbContext>(options => options.AddInterceptors(failure))));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await SqlServerApiFactory.SignInAsync(client, _fixture.Administrator);
        var initial = Move(id);
        await Expect(Conflict, client.PostAsJsonAsync(Moves, initial));
        Assert.True(failure.Triggered);
        await AssertBalance(Stock, id, 0);
        await Success(_client.PostAsJsonAsync(Moves, initial));
        var draft = await Success(_client.PostAsJsonAsync(Transfers, Transfer(other.BranchId, Requested(id, 3))));
        var url = $"{Transfers}/{TransferId(draft)}";
        await Expect(Conflict, client.PostAsJsonAsync($"{url}/dispatch", Token(draft)));
        await AssertBalance(Stock, id, 10);
        var detail = await Success(_client.GetAsync(url));
        Assert.Equal(Version(draft), Version(detail.GetProperty("transfer")));
        Assert.Single(detail.GetProperty("history").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("lines")[0].GetProperty("dispatchedBaseQuantity").ValueKind);
        var transit = await Success(_client.PostAsJsonAsync($"{url}/dispatch", Token(draft)));
        await Expect(Conflict, client.PostAsJsonAsync($"{Destination(other)}/transfers/{TransferId(draft)}/receive", new
        {
            expectedVersion = Version(transit), lines = new[] { Received(detail.GetProperty("lines")[0], 3) }
        }));
        await AssertBalance(Stock, id, 7);
        await AssertBalance(Destination(other), id, 0);
        var after = await Success(_client.GetAsync(url));
        Assert.Equal(Version(transit), Version(after.GetProperty("transfer")));
        Assert.Equal(2, after.GetProperty("history").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").ValueKind);
        await using var scope = _fixture.CreateScope(B);
        Assert.Equal(1, await scope.Db.OrganizationAuditEvents.CountAsync(e => e.ActionCode == "inventory.transfer.dispatched"));
        Assert.False(await scope.Db.OrganizationAuditEvents.AnyAsync(e => e.ActionCode == "inventory.transfer.received"));
    }
}

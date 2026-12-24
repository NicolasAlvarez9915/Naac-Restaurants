using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Tenancy;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;
using Xunit;

namespace Naac.Api.Tests;

public sealed class TenantContextMiddlewareTests
{
    [Theory]
    [InlineData(OrganizationMembershipStatus.Active, NaacUserStatus.Active, OrganizationStatus.Active, true)]
    [InlineData(OrganizationMembershipStatus.Suspended, NaacUserStatus.Active, OrganizationStatus.Active, false)]
    [InlineData(OrganizationMembershipStatus.Active, NaacUserStatus.Suspended, OrganizationStatus.Active, false)]
    [InlineData(OrganizationMembershipStatus.Active, NaacUserStatus.Active, OrganizationStatus.Suspended, false)]
    public async Task OrganizationIsSelectedOnlyForAnActiveMembership(
        OrganizationMembershipStatus membershipStatus,
        NaacUserStatus userStatus,
        OrganizationStatus organizationStatus,
        bool isAllowed)
    {
        await using var factory = new NaacApiFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var userId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        dbContext.AddRange(
            new NaacUser
            {
                Id = userId,
                UserName = "user@example.test",
                NormalizedUserName = "USER@EXAMPLE.TEST",
                Email = "user@example.test",
                NormalizedEmail = "USER@EXAMPLE.TEST",
                DisplayName = "User",
                Status = userStatus
            },
            new Organization
            {
                OrganizationId = organizationId,
                LegalName = "Organization",
                Status = organizationStatus
            },
            new OrganizationMembership
            {
                MembershipId = Guid.NewGuid(),
                UserId = userId,
                OrganizationId = organizationId,
                Status = membershipStatus
            });
        await dbContext.SaveChangesAsync();

        var result = await InvokeAsync(scope.ServiceProvider, userId, organizationId);

        Assert.Equal(isAllowed, result.ReachedNext);
        Assert.Equal(isAllowed ? organizationId : null, result.Tenant.OrganizationId);
        Assert.Equal(
            isAllowed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden,
            result.StatusCode);
    }

    [Fact]
    public async Task RequestsWithoutOrganizationOrUserKeepAnEmptyTenant()
    {
        await using var factory = new NaacApiFactory();
        await using var userScope = factory.Services.CreateAsyncScope();
        var userId = Guid.NewGuid();
        var withoutRoute = await InvokeAsync(userScope.ServiceProvider, userId, null);
        Assert.True(withoutRoute.ReachedNext);
        Assert.Equal(userId, withoutRoute.Tenant.UserId);
        Assert.Null(withoutRoute.Tenant.OrganizationId);

        await using var anonymousScope = factory.Services.CreateAsyncScope();
        var anonymous = await InvokeAsync(anonymousScope.ServiceProvider, null, Guid.NewGuid());
        Assert.True(anonymous.ReachedNext);
        Assert.Null(anonymous.Tenant.UserId);
        Assert.Null(anonymous.Tenant.OrganizationId);
    }

    private static async Task<(bool ReachedNext, int StatusCode, TenantContext Tenant)> InvokeAsync(
        IServiceProvider services,
        Guid? userId,
        Guid? organizationId)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        if (userId is not null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString())],
                "test"));
        }

        if (organizationId is not null)
        {
            context.Request.RouteValues["organizationId"] = organizationId.Value.ToString();
        }

        var reachedNext = false;
        var tenant = services.GetRequiredService<TenantContext>();
        await new TenantContextMiddleware(_ =>
        {
            reachedNext = true;
            return Task.CompletedTask;
        }).InvokeAsync(context, tenant);
        return (reachedNext, context.Response.StatusCode, tenant);
    }
}

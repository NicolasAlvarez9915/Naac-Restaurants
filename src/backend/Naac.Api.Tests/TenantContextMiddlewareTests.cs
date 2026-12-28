using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Naac.Api.Authorization;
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

    [Fact]
    public async Task ActivePlatformAdminCanSelectActiveOrganizationWithoutMembershipButNotSuspendedOrganization()
    {
        await using var factory = new NaacApiFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var userId = Guid.NewGuid();
        var activeOrganization = Guid.NewGuid();
        var suspendedOrganization = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
        dbContext.AddRange(
            new NaacUser
            {
                Id = userId,
                UserName = "platform-admin@example.test",
                NormalizedUserName = "PLATFORM-ADMIN@EXAMPLE.TEST",
                Email = "platform-admin@example.test",
                NormalizedEmail = "PLATFORM-ADMIN@EXAMPLE.TEST",
                DisplayName = "Platform Admin",
                Status = NaacUserStatus.Active
            },
            new Organization
            {
                OrganizationId = activeOrganization,
                LegalName = "Active organization",
                Status = OrganizationStatus.Active
            },
            new Organization
            {
                OrganizationId = suspendedOrganization,
                LegalName = "Suspended organization",
                Status = OrganizationStatus.Suspended
            },
            new RoleTemplate
            {
                RoleTemplateId = templateId,
                Code = "platform-admin",
                Name = "Platform admin",
                AllowedScopeMask = 1,
                IsReadOnly = true
            },
            new UserPlatformRoleTemplateAssignment
            {
                UserId = userId,
                RoleTemplateId = templateId,
                AssignedAtUtc = DateTime.UtcNow
            });
        await dbContext.SaveChangesAsync();

        var active = await InvokeAsync(scope.ServiceProvider, userId, activeOrganization);
        Assert.True(active.ReachedNext);
        Assert.Equal(activeOrganization, active.Tenant.OrganizationId);

        var suspended = await InvokeAsync(scope.ServiceProvider, userId, suspendedOrganization);
        Assert.False(suspended.ReachedNext);
        Assert.Equal(StatusCodes.Status403Forbidden, suspended.StatusCode);
        Assert.Null(suspended.Tenant.OrganizationId);
        Assert.Empty(await dbContext.OrganizationMemberships.ToListAsync());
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
        }).InvokeAsync(
            context,
            tenant,
            services.GetRequiredService<PermissionResolver>());
        return (reachedNext, context.Response.StatusCode, tenant);
    }
}

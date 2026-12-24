using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;

namespace Naac.Api.Rbac;

public static class OrganizationRoleAdminEndpoints
{
    private const string ManageRolesPermission = "roles.manage";

    public static IEndpointRouteBuilder MapOrganizationRoleAdminEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints
            .MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization();

        routes.MapGet("/role-admin-context", GetRoleAdminContextAsync);
        routes.MapGet("/role-templates", ListRoleTemplatesAsync);
        routes.MapGet("/roles", ListRolesAsync);
        routes.MapPost("/roles", CreateRoleAsync);
        routes.MapPost("/roles/clone", CloneRoleAsync);
        routes.MapPut("/roles/{roleId:guid}", UpdateRoleAsync);
        routes.MapGet(
            "/memberships/{membershipId:guid}/role-assignments",
            ListMembershipRoleAssignmentsAsync);
        routes.MapPost(
            "/memberships/{membershipId:guid}/role-assignments",
            GrantMembershipRoleAsync);
        routes.MapDelete(
            "/memberships/{membershipId:guid}/role-assignments/{assignmentId:guid}",
            RevokeMembershipRoleAsync);

        return endpoints;
    }

    private static async Task<IResult> GetRoleAdminContextAsync(
        Guid organizationId,
        HttpContext context,
        NaacDbContext dbContext,
        IAuthorizationService authorizationService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        var memberships = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.User.Status == NaacUserStatus.Active)
            .OrderBy(membership => membership.User.DisplayName)
            .ThenBy(membership => membership.User.Email)
            .Select(membership => new RoleAdminMembershipResponse(
                membership.MembershipId,
                membership.User.DisplayName,
                membership.User.Email!))
            .ToListAsync(context.RequestAborted);

        var restaurants = await dbContext.Restaurants
            .AsNoTracking()
            .Where(restaurant => restaurant.OrganizationId == organizationId
                && restaurant.Status == RestaurantStatus.Active)
            .OrderBy(restaurant => restaurant.Name)
            .Select(restaurant => new RoleAdminRestaurantResponse(
                restaurant.RestaurantId,
                restaurant.Name))
            .ToListAsync(context.RequestAborted);

        var branches = await dbContext.Branches
            .AsNoTracking()
            .Where(branch => branch.OrganizationId == organizationId
                && branch.Status == BranchStatus.Active
                && branch.Restaurant.Status == RestaurantStatus.Active)
            .OrderBy(branch => branch.Name)
            .Select(branch => new RoleAdminBranchResponse(
                branch.BranchId,
                branch.RestaurantId,
                branch.Name))
            .ToListAsync(context.RequestAborted);

        var permissions = await dbContext.Permissions
            .AsNoTracking()
            .Where(permission => permission.ModuleCode != "platform")
            .OrderBy(permission => permission.ModuleCode)
            .ThenBy(permission => permission.PermissionKey)
            .Select(permission => new RoleAdminPermissionResponse(
                permission.PermissionKey,
                permission.ModuleCode,
                permission.Description,
                permission.IsP1))
            .ToListAsync(context.RequestAborted);

        return Results.Ok(new RoleAdminContextResponse(
            memberships,
            restaurants,
            branches,
            permissions));
    }

    private static async Task<IResult> ListRoleTemplatesAsync(
        Guid organizationId,
        HttpContext context,
        NaacDbContext dbContext,
        IAuthorizationService authorizationService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        var templates = await dbContext.RoleTemplates
            .AsNoTracking()
            .Where(template => template.IsReadOnly
                && (template.AllowedScopeMask & 1) == 0
                && (template.AllowedScopeMask & 14) != 0)
            .OrderBy(template => template.Name)
            .Select(template => new RoleTemplateResponse(
                template.RoleTemplateId,
                template.Code,
                template.Name,
                template.Description,
                template.AllowedScopeMask,
                template.RoleTemplatePermissions
                    .Select(grant => grant.PermissionKey)
                    .OrderBy(key => key)
                    .ToArray()))
            .ToListAsync(context.RequestAborted);

        return Results.Ok(templates);
    }

    private static async Task<IResult> ListRolesAsync(
        Guid organizationId,
        HttpContext context,
        NaacDbContext dbContext,
        IAuthorizationService authorizationService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        var roles = await dbContext.OrganizationRoles
            .AsNoTracking()
            .Where(role => role.OrganizationId == organizationId)
            .OrderBy(role => role.Name)
            .Select(role => new OrganizationRoleResponse(
                role.RoleId,
                role.Code,
                role.Name,
                role.Description,
                role.ClonedFromTemplateId,
                role.AllowedScopeMask,
                role.Permissions.Select(grant => grant.PermissionKey)
                    .OrderBy(key => key)
                    .ToArray()))
            .ToListAsync(context.RequestAborted);

        return Results.Ok(roles);
    }

    private static async Task<IResult> CreateRoleAsync(
        Guid organizationId,
        CreateOrganizationRoleRequest request,
        HttpContext context,
        IAuthorizationService authorizationService,
        RbacRoleService roleService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        if (!TryGetActorUserId(context.User, out var actorUserId))
        {
            return Results.Unauthorized();
        }

        if (request.PermissionKeys is null)
        {
            return Results.BadRequest(new { error = "La lista PermissionKeys es obligatoria." });
        }

        try
        {
            var role = await roleService.CreateRoleAsync(
                organizationId,
                ToDefinition(request),
                actorUserId,
                context.RequestAborted);
            return Results.Ok(ToResponse(role));
        }
        catch (RbacDomainException exception)
        {
            return ToFailureResult(exception);
        }
    }

    private static async Task<IResult> CloneRoleAsync(
        Guid organizationId,
        CloneOrganizationRoleRequest request,
        HttpContext context,
        IAuthorizationService authorizationService,
        RbacRoleService roleService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        if (!TryGetActorUserId(context.User, out var actorUserId))
        {
            return Results.Unauthorized();
        }

        try
        {
            var role = await roleService.CloneRoleTemplateAsync(
                request.RoleTemplateId,
                organizationId,
                actorUserId,
                context.RequestAborted);
            return Results.Ok(ToResponse(role));
        }
        catch (RbacDomainException exception)
        {
            return ToFailureResult(exception);
        }
    }

    private static async Task<IResult> UpdateRoleAsync(
        Guid organizationId,
        Guid roleId,
        UpdateOrganizationRoleRequest request,
        HttpContext context,
        IAuthorizationService authorizationService,
        RbacRoleService roleService)
    {
        if (!await CanManageDefinitionsAsync(
                context.User,
                organizationId,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        if (!TryGetActorUserId(context.User, out var actorUserId))
        {
            return Results.Unauthorized();
        }

        if (request.PermissionKeys is null)
        {
            return Results.BadRequest(new { error = "La lista PermissionKeys es obligatoria." });
        }

        try
        {
            var role = await roleService.UpdateRoleAsync(
                organizationId,
                roleId,
                ToDefinition(request),
                actorUserId,
                context.RequestAborted);
            return Results.Ok(ToResponse(role));
        }
        catch (RbacDomainException exception)
        {
            return ToFailureResult(exception);
        }
    }

    private static async Task<IResult> ListMembershipRoleAssignmentsAsync(
        Guid organizationId,
        Guid membershipId,
        HttpContext context,
        NaacDbContext dbContext,
        PermissionResolver permissionResolver,
        IAuthorizationService authorizationService)
    {
        var effectiveGrants = await permissionResolver.GetEffectivePermissionsAsync(
            context.User,
            organizationId,
            context.RequestAborted);
        if (effectiveGrants is null
            || !effectiveGrants.Any(grant => grant.PermissionKey == ManageRolesPermission))
        {
            return Results.Forbid();
        }

        var membershipExists = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .AnyAsync(
                membership => membership.MembershipId == membershipId
                    && membership.OrganizationId == organizationId,
                context.RequestAborted);
        if (!membershipExists)
        {
            return Results.NotFound();
        }

        var assignments = await dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .Where(assignment => assignment.MembershipId == membershipId
                && assignment.OrganizationId == organizationId)
            .OrderBy(assignment => assignment.AssignedAtUtc)
            .Select(assignment => new MembershipRoleAssignmentResponse(
                assignment.AssignmentId,
                assignment.MembershipId,
                assignment.RoleId,
                assignment.Role.Code,
                assignment.ScopeType.ToString(),
                assignment.RestaurantId,
                assignment.BranchId,
                assignment.AssignedAtUtc))
            .ToListAsync(context.RequestAborted);

        var visibleAssignments = new List<MembershipRoleAssignmentResponse>();
        foreach (var assignment in assignments)
        {
            var authorizationContext = await GetAssignmentAuthorizationContextAsync(
                organizationId,
                assignment.ScopeType,
                assignment.RestaurantId,
                assignment.BranchId,
                dbContext,
                context.RequestAborted);
            if (authorizationContext is null)
            {
                continue;
            }

            var authorization = await authorizationService.AuthorizeAsync(
                context.User,
                authorizationContext,
                new PermissionRequirement(ManageRolesPermission));
            if (authorization.Succeeded)
            {
                visibleAssignments.Add(assignment);
            }
        }

        return Results.Ok(visibleAssignments);
    }

    private static async Task<IResult> GrantMembershipRoleAsync(
        Guid organizationId,
        Guid membershipId,
        GrantMembershipRoleRequest request,
        HttpContext context,
        NaacDbContext dbContext,
        IAuthorizationService authorizationService,
        RbacRoleService roleService)
    {
        if (!TryParseScope(request.ScopeType, out var scopeType))
        {
            return Results.BadRequest(new { error = "El scopeType no es válido." });
        }

        var shapeFailure = ValidateResourceShape(scopeType, request.RestaurantId, request.BranchId);
        if (shapeFailure is not null)
        {
            return Results.BadRequest(new { error = shapeFailure });
        }

        var authorizationContext = await GetAssignmentAuthorizationContextAsync(
            organizationId,
            scopeType.ToString(),
            request.RestaurantId,
            request.BranchId,
            dbContext,
            context.RequestAborted);
        if (authorizationContext is null)
        {
            return Results.NotFound();
        }

        if (!await IsAuthorizedAsync(
                context.User,
                authorizationContext,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        var membershipExists = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .AnyAsync(
                membership => membership.MembershipId == membershipId
                    && membership.OrganizationId == organizationId
                    && membership.Status == OrganizationMembershipStatus.Active,
                context.RequestAborted);
        if (!membershipExists)
        {
            return Results.NotFound();
        }

        var roleExists = await dbContext.OrganizationRoles
            .AsNoTracking()
            .AnyAsync(
                role => role.RoleId == request.RoleId
                    && role.OrganizationId == organizationId,
                context.RequestAborted);
        if (!roleExists)
        {
            return Results.NotFound();
        }

        if (!TryGetActorUserId(context.User, out var actorUserId))
        {
            return Results.Unauthorized();
        }

        try
        {
            var assignment = await roleService.AssignMembershipRoleAsync(
                membershipId,
                request.RoleId,
                scopeType,
                actorUserId,
                request.RestaurantId,
                request.BranchId,
                context.RequestAborted);
            return Results.Ok(ToResponse(assignment));
        }
        catch (RbacDomainException exception)
        {
            return ToFailureResult(exception);
        }
    }

    private static async Task<IResult> RevokeMembershipRoleAsync(
        Guid organizationId,
        Guid membershipId,
        Guid assignmentId,
        HttpContext context,
        NaacDbContext dbContext,
        IAuthorizationService authorizationService,
        RbacRoleService roleService)
    {
        var assignment = await dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .Where(item => item.AssignmentId == assignmentId
                && item.MembershipId == membershipId
                && item.OrganizationId == organizationId)
            .Select(item => new
            {
                item.ScopeType,
                item.RestaurantId,
                item.BranchId
            })
            .SingleOrDefaultAsync(context.RequestAborted);
        if (assignment is null)
        {
            return Results.NotFound();
        }

        var authorizationContext = await GetAssignmentAuthorizationContextAsync(
            organizationId,
            assignment.ScopeType.ToString(),
            assignment.RestaurantId,
            assignment.BranchId,
            dbContext,
            context.RequestAborted);
        if (authorizationContext is null)
        {
            return Results.NotFound();
        }

        if (!await IsAuthorizedAsync(
                context.User,
                authorizationContext,
                authorizationService,
                context.RequestAborted))
        {
            return Results.Forbid();
        }

        if (!TryGetActorUserId(context.User, out var actorUserId))
        {
            return Results.Unauthorized();
        }

        try
        {
            await roleService.RevokeMembershipRoleAsync(
                organizationId,
                membershipId,
                assignmentId,
                actorUserId,
                context.RequestAborted);
            return Results.NoContent();
        }
        catch (RbacDomainException exception)
        {
            return ToFailureResult(exception);
        }
    }

    private static async Task<bool> CanManageDefinitionsAsync(
        ClaimsPrincipal principal,
        Guid organizationId,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken) =>
        await IsAuthorizedAsync(
            principal,
            new OrganizationPermissionContext(
                organizationId,
                new OrganizationAuthorizationResource(organizationId)),
            authorizationService,
            cancellationToken);

    private static async Task<bool> IsAuthorizedAsync(
        ClaimsPrincipal principal,
        OrganizationPermissionContext authorizationContext,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await authorizationService.AuthorizeAsync(
            principal,
            authorizationContext,
            new PermissionRequirement(ManageRolesPermission));
        return result.Succeeded;
    }

    private static async Task<OrganizationPermissionContext?> GetAssignmentAuthorizationContextAsync(
        Guid organizationId,
        string scopeType,
        Guid? restaurantId,
        Guid? branchId,
        NaacDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (!TryParseScope(scopeType, out var parsedScope)
            || ValidateResourceShape(parsedScope, restaurantId, branchId) is not null)
        {
            return null;
        }

        AuthorizationResource resource = parsedScope switch
        {
            MembershipRoleScopeType.Organization =>
                new OrganizationAuthorizationResource(organizationId),
            MembershipRoleScopeType.Restaurant =>
                new RestaurantAuthorizationResource(restaurantId!.Value),
            MembershipRoleScopeType.Branch =>
                new BranchAuthorizationResource(branchId!.Value),
            _ => throw new InvalidOperationException("Scope RBAC no reconocido.")
        };

        var resourceExists = parsedScope switch
        {
            MembershipRoleScopeType.Organization => await dbContext.Organizations
                .AsNoTracking()
                .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken),
            MembershipRoleScopeType.Restaurant => await dbContext.Restaurants
                .AsNoTracking()
                .AnyAsync(
                    item => item.RestaurantId == restaurantId
                        && item.OrganizationId == organizationId,
                    cancellationToken),
            MembershipRoleScopeType.Branch => await dbContext.Branches
                .AsNoTracking()
                .AnyAsync(
                    item => item.BranchId == branchId
                        && item.OrganizationId == organizationId,
                    cancellationToken),
            _ => false
        };

        return resourceExists
            ? new OrganizationPermissionContext(organizationId, resource)
            : null;
    }

    private static string? ValidateResourceShape(
        MembershipRoleScopeType scopeType,
        Guid? restaurantId,
        Guid? branchId)
    {
        var valid = scopeType switch
        {
            MembershipRoleScopeType.Organization => restaurantId is null && branchId is null,
            MembershipRoleScopeType.Restaurant => restaurantId is not null && branchId is null,
            MembershipRoleScopeType.Branch => restaurantId is null && branchId is not null,
            _ => false
        };

        return valid ? null : "Los identificadores de recurso no coinciden con el scope.";
    }

    private static bool TryParseScope(string? value, out MembershipRoleScopeType scopeType)
    {
        scopeType = value switch
        {
            nameof(MembershipRoleScopeType.Organization) => MembershipRoleScopeType.Organization,
            nameof(MembershipRoleScopeType.Restaurant) => MembershipRoleScopeType.Restaurant,
            nameof(MembershipRoleScopeType.Branch) => MembershipRoleScopeType.Branch,
            _ => (MembershipRoleScopeType)0
        };
        return Enum.IsDefined(scopeType);
    }

    private static bool TryGetActorUserId(ClaimsPrincipal principal, out Guid userId) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static OrganizationRoleDefinition ToDefinition(
        CreateOrganizationRoleRequest request) =>
        new(
            request.Code ?? string.Empty,
            request.Name ?? string.Empty,
            request.Description,
            request.AllowedScopeMask,
            request.PermissionKeys!);

    private static OrganizationRoleDefinition ToDefinition(
        UpdateOrganizationRoleRequest request) =>
        new(
            request.Code ?? string.Empty,
            request.Name ?? string.Empty,
            request.Description,
            request.AllowedScopeMask,
            request.PermissionKeys!);

    private static OrganizationRoleResponse ToResponse(OrganizationRole role) =>
        new(
            role.RoleId,
            role.Code,
            role.Name,
            role.Description,
            role.ClonedFromTemplateId,
            role.AllowedScopeMask,
            role.Permissions
                .Select(grant => grant.PermissionKey)
                .OrderBy(key => key)
                .ToArray());

    private static MembershipRoleAssignmentResponse ToResponse(
        MembershipRoleAssignment assignment) =>
        new(
            assignment.AssignmentId,
            assignment.MembershipId,
            assignment.RoleId,
            assignment.Role.Code,
            assignment.ScopeType.ToString(),
            assignment.RestaurantId,
            assignment.BranchId,
            assignment.AssignedAtUtc);

    private static IResult ToFailureResult(RbacDomainException exception) =>
        exception.Failure switch
        {
            RbacDomainFailure.InvalidInput =>
                Results.BadRequest(new { error = exception.Message }),
            RbacDomainFailure.NotFound => Results.NotFound(),
            RbacDomainFailure.Conflict =>
                Results.Conflict(new { error = exception.Message }),
            _ => throw new InvalidOperationException("Fallo RBAC no reconocido.")
        };
}

public sealed record CreateOrganizationRoleRequest(
    string? Code,
    string? Name,
    string? Description,
    byte AllowedScopeMask,
    IReadOnlyList<string>? PermissionKeys);

public sealed record UpdateOrganizationRoleRequest(
    string? Code,
    string? Name,
    string? Description,
    byte AllowedScopeMask,
    IReadOnlyList<string>? PermissionKeys);

public sealed record CloneOrganizationRoleRequest(Guid RoleTemplateId);

public sealed record GrantMembershipRoleRequest(
    Guid RoleId,
    string? ScopeType,
    Guid? RestaurantId,
    Guid? BranchId);

public sealed record RoleAdminContextResponse(
    IReadOnlyList<RoleAdminMembershipResponse> Memberships,
    IReadOnlyList<RoleAdminRestaurantResponse> Restaurants,
    IReadOnlyList<RoleAdminBranchResponse> Branches,
    IReadOnlyList<RoleAdminPermissionResponse> Permissions);

public sealed record RoleAdminMembershipResponse(
    Guid MembershipId,
    string DisplayName,
    string Email);

public sealed record RoleAdminRestaurantResponse(Guid RestaurantId, string Name);

public sealed record RoleAdminBranchResponse(Guid BranchId, Guid RestaurantId, string Name);

public sealed record RoleAdminPermissionResponse(
    string PermissionKey,
    string ModuleCode,
    string Description,
    bool IsP1);

public sealed record RoleTemplateResponse(
    Guid RoleTemplateId,
    string Code,
    string Name,
    string? Description,
    byte AllowedScopeMask,
    IEnumerable<string> PermissionKeys);

public sealed record OrganizationRoleResponse(
    Guid RoleId,
    string Code,
    string Name,
    string? Description,
    Guid? ClonedFromTemplateId,
    byte AllowedScopeMask,
    IEnumerable<string> PermissionKeys);

public sealed record MembershipRoleAssignmentResponse(
    Guid AssignmentId,
    Guid MembershipId,
    Guid RoleId,
    string RoleCode,
    string ScopeType,
    Guid? RestaurantId,
    Guid? BranchId,
    DateTime AssignedAtUtc);

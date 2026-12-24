using Microsoft.AspNetCore.Authorization;

namespace Naac.Api.Authorization;

public sealed record PermissionRequirement(string PermissionKey) : IAuthorizationRequirement;

public abstract record AuthorizationResource;

public sealed record OrganizationAuthorizationResource(Guid OrganizationId) : AuthorizationResource;

public sealed record RestaurantAuthorizationResource(Guid RestaurantId) : AuthorizationResource;

public sealed record BranchAuthorizationResource(Guid BranchId) : AuthorizationResource;

public sealed record OrganizationPermissionContext(
    Guid OrganizationId,
    AuthorizationResource? Resource = null);

public sealed record PlatformPermissionContext;

public sealed record EffectivePermissionGrant(
    string PermissionKey,
    string ScopeType,
    Guid ResourceId);

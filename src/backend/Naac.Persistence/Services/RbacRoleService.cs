using System.Data;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Services;

public sealed record OrganizationRoleDefinition(
    string Code,
    string Name,
    string? Description,
    byte AllowedScopeMask,
    IReadOnlyCollection<string> PermissionKeys);

public enum RbacDomainFailure
{
    InvalidInput,
    NotFound,
    Conflict
}

public sealed class RbacDomainException(
    RbacDomainFailure failure,
    string message) : InvalidOperationException(message)
{
    public RbacDomainFailure Failure { get; } = failure;
}

public sealed class RbacRoleService(NaacDbContext dbContext)
{
    private const byte PlatformScope = 1;
    private const byte OrganizationScopeMask = 2 | 4 | 8;
    private const string PlatformModule = "platform";
    private const string PlatformAdminTemplateCode = "platform-admin";
    private const string AuditOperationsRead = "audit.operations.read";
    private const string RolesManage = "roles.manage";

    public async Task<OrganizationRole> CreateRoleAsync(
        Guid organizationId,
        OrganizationRoleDefinition definition,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await EnsureActiveOrganizationAsync(organizationId, cancellationToken);
        await ValidateDefinitionAsync(organizationId, definition, null, cancellationToken);

        var role = CreateRole(organizationId, definition);
        dbContext.OrganizationRoles.Add(role);
        AddAuditEvent(
            organizationId,
            actorUserId,
            "rbac.role.created",
            "OrganizationRole",
            role.RoleId,
            new
            {
                allowedScopeMask = role.AllowedScopeMask,
                permissionKeys = PermissionKeys(role)
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return role;
    }

    public async Task<OrganizationRole> CloneRoleTemplateAsync(
        Guid roleTemplateId,
        Guid organizationId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await EnsureActiveOrganizationAsync(organizationId, cancellationToken);
        var role = await CloneRoleCoreAsync(roleTemplateId, organizationId, cancellationToken);
        AddAuditEvent(
            organizationId,
            actorUserId,
            "rbac.role.cloned",
            "OrganizationRole",
            role.RoleId,
            new
            {
                roleTemplateId,
                allowedScopeMask = role.AllowedScopeMask,
                permissionKeys = PermissionKeys(role)
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return role;
    }

    public async Task<OrganizationRole> UpdateRoleAsync(
        Guid organizationId,
        Guid roleId,
        OrganizationRoleDefinition definition,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await EnsureActiveOrganizationAsync(organizationId, cancellationToken);
        var role = await dbContext.OrganizationRoles
            .Include(item => item.Permissions)
            .SingleOrDefaultAsync(
                item => item.RoleId == roleId && item.OrganizationId == organizationId,
                cancellationToken)
            ?? throw NotFound("El rol organizacional no existe.");

        await ValidateDefinitionAsync(organizationId, definition, roleId, cancellationToken);
        await EnsureUpdateKeepsAuditSeparationAsync(role, definition, cancellationToken);
        if ((definition.AllowedScopeMask & (byte)MembershipRoleScopeType.Organization) == 0
            || !definition.PermissionKeys.Contains(RolesManage, StringComparer.Ordinal))
        {
            await EnsureAdministratorRemainsAsync(
                organizationId,
                assignment => assignment.RoleId == roleId,
                assignment => assignment.RoleId != roleId,
                cancellationToken);
        }

        var previousScopeMask = role.AllowedScopeMask;
        var previousPermissionKeys = PermissionKeys(role);
        role.Code = definition.Code.Trim();
        role.Name = definition.Name.Trim();
        role.Description = NormalizeDescription(definition.Description);
        role.AllowedScopeMask = definition.AllowedScopeMask;
        role.UpdatedAtUtc = DateTime.UtcNow;

        dbContext.OrganizationRolePermissions.RemoveRange(role.Permissions);
        role.Permissions.Clear();
        foreach (var permissionKey in definition.PermissionKeys.Order(StringComparer.Ordinal))
        {
            role.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = role.RoleId,
                PermissionKey = permissionKey
            });
        }

        AddAuditEvent(
            organizationId,
            actorUserId,
            "rbac.role.updated",
            "OrganizationRole",
            role.RoleId,
            new
            {
                previousScopeMask,
                newScopeMask = role.AllowedScopeMask,
                previousPermissionKeys,
                newPermissionKeys = PermissionKeys(role)
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return role;
    }

    public async Task<MembershipRoleAssignment> AssignMembershipRoleAsync(
        Guid membershipId,
        Guid roleId,
        MembershipRoleScopeType scopeType,
        Guid actorUserId,
        Guid? restaurantId = null,
        Guid? branchId = null,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var assignment = await AssignRoleCoreAsync(
            membershipId,
            roleId,
            scopeType,
            restaurantId,
            branchId,
            actorUserId,
            cancellationToken);

        AddAuditEvent(
            assignment.OrganizationId,
            actorUserId,
            "rbac.assignment.granted",
            "MembershipRoleAssignment",
            assignment.AssignmentId,
            AssignmentDetails(assignment));

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return assignment;
    }

    public async Task RevokeMembershipRoleAsync(
        Guid organizationId,
        Guid membershipId,
        Guid assignmentId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var assignment = await dbContext.MembershipRoleAssignments
            .Include(item => item.Membership)
            .SingleOrDefaultAsync(
                item => item.AssignmentId == assignmentId
                    && item.MembershipId == membershipId
                    && item.OrganizationId == organizationId,
                cancellationToken)
            ?? throw NotFound("La asignación no existe en la organización indicada.");

        if (assignment.Membership.Status != OrganizationMembershipStatus.Active)
        {
            throw Conflict("Solo se pueden revocar asignaciones de membresías activas.");
        }

        await EnsureActiveOrganizationAsync(organizationId, cancellationToken);
        await EnsureAdministratorRemainsAsync(
            organizationId,
            item => item.AssignmentId == assignmentId,
            item => item.AssignmentId != assignmentId,
            cancellationToken);
        dbContext.MembershipRoleAssignments.Remove(assignment);
        AddAuditEvent(
            organizationId,
            actorUserId,
            "rbac.assignment.revoked",
            "MembershipRoleAssignment",
            assignmentId,
            AssignmentDetails(assignment));

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<OrganizationRole> BootstrapOrganizationAdminAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        var role = await BootstrapOrganizationAdminWithinTransactionAsync(
            organizationId,
            userId,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return role;
    }

    public async Task<OrganizationRole> BootstrapOrganizationAdminWithinTransactionAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        return await BootstrapOrganizationAdminWithinTransactionCoreAsync(
            organizationId,
            userId,
            assignedByUserId: null,
            cancellationToken);
    }

    public async Task<OrganizationRole> BootstrapOrganizationAdminWithinTransactionAsync(
        Guid organizationId,
        Guid userId,
        Guid assignedByUserId,
        CancellationToken cancellationToken = default)
    {
        return await BootstrapOrganizationAdminWithinTransactionCoreAsync(
            organizationId,
            userId,
            assignedByUserId,
            cancellationToken);
    }

    private async Task<OrganizationRole> BootstrapOrganizationAdminWithinTransactionCoreAsync(
        Guid organizationId,
        Guid userId,
        Guid? assignedByUserId,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Organization-admin bootstrap requires the caller's transaction.");
        }

        var organization = await dbContext.Organizations
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId, cancellationToken)
            ?? throw NotFound("La organización no existe.");

        if (organization.Status != OrganizationStatus.Active)
        {
            throw Conflict("La organización no está activa.");
        }

        var user = await dbContext.Users
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken)
            ?? throw NotFound("El usuario no existe.");
        if (user.Status != NaacUserStatus.Active)
        {
            throw Conflict("El usuario no está activo.");
        }

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.UserId == userId,
                cancellationToken)
            ?? throw NotFound("El usuario no tiene membresía en la organización.");
        if (membership.Status != OrganizationMembershipStatus.Active)
        {
            throw Conflict("La membresía del usuario no está activa.");
        }

        if (await dbContext.MembershipRoleAssignments.AnyAsync(
                assignment => assignment.OrganizationId == organizationId,
                cancellationToken))
        {
            throw Conflict("La organización ya tiene asignaciones de roles.");
        }

        var template = await dbContext.RoleTemplates
            .SingleOrDefaultAsync(item => item.Code == "organization-admin", cancellationToken)
            ?? throw NotFound("La plantilla organization-admin no existe.");
        if (!template.IsReadOnly
            || (template.AllowedScopeMask & OrganizationScopeMask) == 0
            || (template.AllowedScopeMask & PlatformScope) != 0)
        {
            throw Conflict("La plantilla organization-admin no es válida para el bootstrap.");
        }

        var role = await CloneRoleCoreAsync(
            template.RoleTemplateId,
            organizationId,
            cancellationToken);
        var assignment = await AssignRoleCoreAsync(
            membership.MembershipId,
            role.RoleId,
            MembershipRoleScopeType.Organization,
            null,
            null,
            assignedByUserId,
            cancellationToken,
            role);

        AddAuditEvent(
            organizationId,
            assignedByUserId,
            "rbac.bootstrap.organization_admin",
            "MembershipRoleAssignment",
            assignment.AssignmentId,
            new
            {
                membershipId = membership.MembershipId,
                roleId = role.RoleId,
                assignmentId = assignment.AssignmentId,
                roleTemplateId = template.RoleTemplateId,
                scopeType = (byte)MembershipRoleScopeType.Organization
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        return role;
    }

    public async Task<UserPlatformRoleTemplateAssignment> AssignPlatformRoleTemplateAsync(
        Guid userId,
        Guid roleTemplateId,
        Guid? assignedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        var template = await dbContext.RoleTemplates
            .SingleOrDefaultAsync(item => item.RoleTemplateId == roleTemplateId, cancellationToken)
            ?? throw NotFound("La plantilla de rol no existe.");

        return await AssignPlatformRoleTemplateCoreAsync(
            userId,
            template,
            assignedByUserId,
            cancellationToken);
    }

    public async Task<UserPlatformRoleTemplateAssignment> BootstrapPlatformAdminWithinTransactionAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Platform-admin bootstrap requires the caller's transaction.");
        }

        var template = await dbContext.RoleTemplates
            .Include(item => item.RoleTemplatePermissions)
                .ThenInclude(grant => grant.Permission)
            .SingleOrDefaultAsync(
                item => item.Code == PlatformAdminTemplateCode,
                cancellationToken)
            ?? throw NotFound("La plantilla platform-admin no existe.");

        if (!template.IsReadOnly
            || template.AllowedScopeMask != PlatformScope
            || template.RoleTemplatePermissions.Any(
                grant => !string.Equals(
                    grant.Permission.ModuleCode,
                    PlatformModule,
                    StringComparison.Ordinal)))
        {
            throw Conflict("La plantilla platform-admin no es válida para el bootstrap.");
        }

        var user = await dbContext.Users
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken)
            ?? throw NotFound("El usuario no existe.");
        if (user.Status != NaacUserStatus.Active)
        {
            throw Conflict("El usuario no está activo.");
        }

        return await AssignPlatformRoleTemplateCoreAsync(
            userId,
            template,
            assignedByUserId: null,
            cancellationToken);
    }

    private async Task<UserPlatformRoleTemplateAssignment> AssignPlatformRoleTemplateCoreAsync(
        Guid userId,
        RoleTemplate template,
        Guid? assignedByUserId,
        CancellationToken cancellationToken)
    {
        var roleTemplateId = template.RoleTemplateId;
        if ((template.AllowedScopeMask & PlatformScope) == 0)
        {
            throw Invalid("Solo se pueden asignar como roles de plataforma plantillas cuyo ámbito incluya Platform.");
        }

        if (await dbContext.UserPlatformRoleTemplateAssignments.AnyAsync(
                assignment => assignment.UserId == userId
                    && assignment.RoleTemplateId == roleTemplateId,
                cancellationToken))
        {
            throw Conflict("La asignación de plataforma idéntica ya existe.");
        }

        var assignment = new UserPlatformRoleTemplateAssignment
        {
            UserId = userId,
            RoleTemplateId = roleTemplateId,
            AssignedAtUtc = DateTime.UtcNow,
            AssignedByUserId = assignedByUserId
        };

        dbContext.UserPlatformRoleTemplateAssignments.Add(assignment);
        await dbContext.SaveChangesAsync(cancellationToken);
        return assignment;
    }

    private async Task<OrganizationRole> CloneRoleCoreAsync(
        Guid roleTemplateId,
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        var template = await dbContext.RoleTemplates
            .Include(item => item.RoleTemplatePermissions)
            .SingleOrDefaultAsync(
                item => item.RoleTemplateId == roleTemplateId,
                cancellationToken)
            ?? throw NotFound("La plantilla de rol no existe.");

        if (!template.IsReadOnly)
        {
            throw Invalid("Solo se pueden clonar plantillas de solo lectura.");
        }

        if ((template.AllowedScopeMask & PlatformScope) != 0
            || (template.AllowedScopeMask & OrganizationScopeMask) == 0
            || (template.AllowedScopeMask & ~OrganizationScopeMask) != 0)
        {
            throw Invalid("Las plantillas de plataforma no se pueden clonar como roles organizacionales.");
        }

        var permissionCatalog = await LoadPermissionCatalogAsync(cancellationToken);
        if (template.RoleTemplatePermissions.Any(grant =>
                !permissionCatalog.TryGetValue(grant.PermissionKey, out var moduleCode)
                || string.Equals(moduleCode, PlatformModule, StringComparison.Ordinal)))
        {
            throw Conflict("La plantilla contiene permisos no válidos para un rol organizacional.");
        }

        if (await dbContext.OrganizationRoles.AnyAsync(
                role => role.OrganizationId == organizationId && role.Code == template.Code,
                cancellationToken))
        {
            throw Conflict($"La organización ya tiene un rol con el código '{template.Code}'.");
        }

        var now = DateTime.UtcNow;
        var role = new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = template.Code,
            Name = template.Name,
            Description = template.Description,
            ClonedFromTemplateId = template.RoleTemplateId,
            AllowedScopeMask = template.AllowedScopeMask,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        foreach (var grant in template.RoleTemplatePermissions)
        {
            role.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = role.RoleId,
                PermissionKey = grant.PermissionKey
            });
        }

        dbContext.OrganizationRoles.Add(role);
        return role;
    }

    private async Task<MembershipRoleAssignment> AssignRoleCoreAsync(
        Guid membershipId,
        Guid roleId,
        MembershipRoleScopeType scopeType,
        Guid? restaurantId,
        Guid? branchId,
        Guid? assignedByUserId,
        CancellationToken cancellationToken,
        OrganizationRole? roleOverride = null)
    {
        ValidateScopeShape(scopeType, restaurantId, branchId);

        var membership = await dbContext.OrganizationMemberships
            .SingleOrDefaultAsync(
                item => item.MembershipId == membershipId,
                cancellationToken)
            ?? throw NotFound("La membresía no existe.");

        if (membership.Status != OrganizationMembershipStatus.Active)
        {
            throw Conflict("Solo se pueden asignar roles a membresías activas.");
        }

        await EnsureActiveOrganizationAsync(membership.OrganizationId, cancellationToken);

        var role = roleOverride;
        if (role is null)
        {
            role = await dbContext.OrganizationRoles
                .Include(item => item.Permissions)
                .SingleOrDefaultAsync(
                    item => item.RoleId == roleId && item.OrganizationId == membership.OrganizationId,
                    cancellationToken)
                ?? throw NotFound("El rol organizacional no pertenece a la organización de la membresía.");
        }

        if (role.RoleId != roleId || role.OrganizationId != membership.OrganizationId)
        {
            throw NotFound("El rol organizacional no pertenece a la organización de la membresía.");
        }

        if ((role.AllowedScopeMask & (byte)scopeType) == 0)
        {
            throw Invalid("El rol no admite el ámbito solicitado.");
        }

        var rolePermissionKeys = PermissionKeys(role);
        if (await dbContext.Permissions.AnyAsync(
                permission => permission.ModuleCode == PlatformModule
                    && rolePermissionKeys.Contains(permission.PermissionKey),
                cancellationToken))
        {
            throw Conflict("El rol contiene permisos de plataforma y no se puede asignar en una organización.");
        }

        await ValidateResourceOwnershipAsync(
            membership.OrganizationId,
            scopeType,
            restaurantId,
            branchId,
            cancellationToken);

        if (await dbContext.MembershipRoleAssignments.AnyAsync(
                assignment => assignment.MembershipId == membershipId
                    && assignment.RoleId == roleId
                    && assignment.ScopeType == scopeType
                    && assignment.RestaurantId == restaurantId
                    && assignment.BranchId == branchId,
                cancellationToken))
        {
            throw Conflict("La asignación idéntica ya existe.");
        }

        var existingAssignments = await dbContext.MembershipRoleAssignments
            .Where(assignment => assignment.MembershipId == membershipId)
            .Include(assignment => assignment.Role)
                .ThenInclude(existingRole => existingRole.Permissions)
            .ToListAsync(cancellationToken);

        var candidate = new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = membership.MembershipId,
            OrganizationId = membership.OrganizationId,
            RoleId = role.RoleId,
            ScopeType = scopeType,
            RestaurantId = restaurantId,
            BranchId = branchId,
            AssignedByUserId = assignedByUserId,
            AssignedAtUtc = DateTime.UtcNow,
            Role = role
        };

        var branchRestaurantIds = await LoadBranchRestaurantIdsAsync(
            membership.OrganizationId,
            existingAssignments.Append(candidate),
            cancellationToken);
        if (existingAssignments.Any(existing =>
                MixesAuditAndWrite(rolePermissionKeys, PermissionKeys(existing.Role))
                && ScopesOverlap(existing, candidate, branchRestaurantIds)))
        {
            throw AuditWriteConflict();
        }

        dbContext.MembershipRoleAssignments.Add(candidate);
        return candidate;
    }

    /// <summary>
    /// Evaluates the proposed definition before the tracked role is modified, so a rejected update
    /// leaves nothing pending in the context. Assignments are considered even when their scope is
    /// outside the role's mask, because a later mask change could make them effective again.
    /// </summary>
    private async Task EnsureUpdateKeepsAuditSeparationAsync(
        OrganizationRole role,
        OrganizationRoleDefinition definition,
        CancellationToken cancellationToken)
    {
        var assignments = await dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .Where(assignment => assignment.OrganizationId == role.OrganizationId
                && dbContext.MembershipRoleAssignments.Any(affected =>
                    affected.RoleId == role.RoleId
                    && affected.MembershipId == assignment.MembershipId))
            .Include(assignment => assignment.Role)
                .ThenInclude(assignedRole => assignedRole.Permissions)
            .ToListAsync(cancellationToken);
        var editedAssignments = assignments
            .Where(assignment => assignment.RoleId == role.RoleId)
            .ToLookup(assignment => assignment.MembershipId);
        var conflictingAssignments = assignments
            .Where(assignment => assignment.RoleId != role.RoleId
                && MixesAuditAndWrite(definition.PermissionKeys, PermissionKeys(assignment.Role)))
            .ToArray();
        if (conflictingAssignments.Length == 0)
        {
            return;
        }

        var branchRestaurantIds = await LoadBranchRestaurantIdsAsync(
            role.OrganizationId,
            assignments,
            cancellationToken);
        if (conflictingAssignments.Any(other => editedAssignments[other.MembershipId]
                .Any(edited => ScopesOverlap(edited, other, branchRestaurantIds))))
        {
            throw AuditWriteConflict();
        }
    }

    /// <summary>
    /// ADR-003: an active organization keeps at least one active membership of an active user with
    /// <c>roles.manage</c> over the whole organization. Call it inside the serializable transaction
    /// that makes the change, before modifying anything. Any future operation that suspends or
    /// revokes memberships, or deactivates users, must enforce this same rule.
    /// </summary>
    private async Task EnsureAdministratorRemainsAsync(
        Guid organizationId,
        Expression<Func<MembershipRoleAssignment, bool>> affected,
        Expression<Func<MembershipRoleAssignment, bool>> unaffected,
        CancellationToken cancellationToken)
    {
        var administrators = dbContext.MembershipRoleAssignments
            .Where(assignment => assignment.OrganizationId == organizationId
                && assignment.ScopeType == MembershipRoleScopeType.Organization
                && assignment.Membership.Status == OrganizationMembershipStatus.Active
                && assignment.Membership.User.Status == NaacUserStatus.Active
                && (assignment.Role.AllowedScopeMask & (byte)MembershipRoleScopeType.Organization) != 0
                && assignment.Role.Permissions.Any(grant => grant.PermissionKey == RolesManage));

        // Changes that do not remove an effective administrator are never blocked.
        if (await administrators.AnyAsync(affected, cancellationToken)
            && !await administrators.AnyAsync(unaffected, cancellationToken))
        {
            throw Conflict(
                "No se puede quitar al último administrador de roles de la organización. "
                + "Asigna primero a otra persona activa un rol que permita administrar roles en toda la organización.");
        }
    }

    private async Task<Dictionary<Guid, Guid>> LoadBranchRestaurantIdsAsync(
        Guid organizationId,
        IEnumerable<MembershipRoleAssignment> assignments,
        CancellationToken cancellationToken)
    {
        var branchIds = assignments
            .Where(assignment => assignment.ScopeType == MembershipRoleScopeType.Branch)
            .Select(assignment => assignment.BranchId!.Value)
            .Distinct()
            .ToArray();
        var branchRestaurantIds = await dbContext.Branches
            .Where(branch => branch.OrganizationId == organizationId
                && branchIds.Contains(branch.BranchId))
            .ToDictionaryAsync(branch => branch.BranchId, branch => branch.RestaurantId, cancellationToken);

        if (branchRestaurantIds.Count != branchIds.Length)
        {
            throw Conflict(
                "Una asignación existente referencia una sucursal que ya no pertenece a la organización.");
        }

        return branchRestaurantIds;
    }

    private async Task ValidateDefinitionAsync(
        Guid organizationId,
        OrganizationRoleDefinition definition,
        Guid? excludedRoleId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(definition.Code)
            || definition.Code.Trim().Length > 80
            || string.IsNullOrWhiteSpace(definition.Name)
            || definition.Name.Trim().Length > 120
            || definition.Description?.Length > 300)
        {
            throw Invalid("El código, nombre o descripción del rol no cumple los límites permitidos.");
        }

        if ((definition.AllowedScopeMask & PlatformScope) != 0
            || definition.AllowedScopeMask == 0
            || (definition.AllowedScopeMask & ~OrganizationScopeMask) != 0)
        {
            throw Invalid("El ámbito del rol debe incluir únicamente scopes organizacionales.");
        }

        if (definition.PermissionKeys is null)
        {
            throw Invalid("La lista de permisos es obligatoria.");
        }

        var keys = definition.PermissionKeys.ToArray();
        if (keys.Any(string.IsNullOrWhiteSpace)
            || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length)
        {
            throw Invalid("La lista de permisos contiene valores vacíos o duplicados.");
        }

        var permissionCatalog = await LoadPermissionCatalogAsync(cancellationToken);

        foreach (var permissionKey in keys)
        {
            if (!permissionCatalog.TryGetValue(permissionKey, out var permission))
            {
                throw Invalid($"El permiso '{permissionKey}' no existe en el catálogo.");
            }

            if (string.Equals(permission, PlatformModule, StringComparison.Ordinal))
            {
                throw Invalid("Los permisos del módulo platform no se pueden asignar a roles organizacionales.");
            }

        }

        var code = definition.Code.Trim();
        if (await dbContext.OrganizationRoles.AnyAsync(
                role => role.OrganizationId == organizationId
                    && role.Code == code
                    && role.RoleId != excludedRoleId,
                cancellationToken))
        {
            throw Conflict("La organización ya tiene un rol con ese código.");
        }
    }

    private async Task<Dictionary<string, string>> LoadPermissionCatalogAsync(
        CancellationToken cancellationToken) =>
        await dbContext.Permissions
            .AsNoTracking()
            .Select(permission => new { permission.PermissionKey, permission.ModuleCode })
            .ToDictionaryAsync(
                permission => permission.PermissionKey,
                permission => permission.ModuleCode,
                StringComparer.Ordinal,
                cancellationToken);

    private async Task EnsureActiveOrganizationAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        var status = await dbContext.Organizations
            .Where(organization => organization.OrganizationId == organizationId)
            .Select(organization => (OrganizationStatus?)organization.Status)
            .SingleOrDefaultAsync(cancellationToken);

        if (status is null)
        {
            throw NotFound("La organización no existe.");
        }

        if (status != OrganizationStatus.Active)
        {
            throw Conflict("La organización no está activa.");
        }
    }

    private async Task ValidateResourceOwnershipAsync(
        Guid organizationId,
        MembershipRoleScopeType scopeType,
        Guid? restaurantId,
        Guid? branchId,
        CancellationToken cancellationToken)
    {
        var belongsToOrganization = scopeType switch
        {
            MembershipRoleScopeType.Organization => true,
            MembershipRoleScopeType.Restaurant => await dbContext.Restaurants.AnyAsync(
                restaurant => restaurant.RestaurantId == restaurantId
                    && restaurant.OrganizationId == organizationId,
                cancellationToken),
            MembershipRoleScopeType.Branch => await dbContext.Branches.AnyAsync(
                branch => branch.BranchId == branchId
                    && branch.OrganizationId == organizationId,
                cancellationToken),
            _ => false
        };

        if (!belongsToOrganization)
        {
            throw NotFound("El restaurante o sucursal no pertenece a la organización de la membresía.");
        }
    }

    private static OrganizationRole CreateRole(
        Guid organizationId,
        OrganizationRoleDefinition definition)
    {
        var now = DateTime.UtcNow;
        var role = new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = definition.Code.Trim(),
            Name = definition.Name.Trim(),
            Description = NormalizeDescription(definition.Description),
            AllowedScopeMask = definition.AllowedScopeMask,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        foreach (var permissionKey in definition.PermissionKeys.Order(StringComparer.Ordinal))
        {
            role.Permissions.Add(new OrganizationRolePermission
            {
                RoleId = role.RoleId,
                PermissionKey = permissionKey
            });
        }

        return role;
    }

    private void AddAuditEvent(
        Guid organizationId,
        Guid? actorUserId,
        string actionCode,
        string subjectType,
        Guid subjectId,
        object details)
    {
        dbContext.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            OrganizationId = organizationId,
            ActorUserId = actorUserId,
            ActionCode = actionCode,
            SubjectType = subjectType,
            SubjectId = subjectId,
            OccurredAtUtc = DateTime.UtcNow,
            DetailsJson = JsonSerializer.Serialize(details)
        });
    }

    private static object AssignmentDetails(MembershipRoleAssignment assignment) => new
    {
        assignment.MembershipId,
        assignment.RoleId,
        scopeType = (byte)assignment.ScopeType,
        assignment.RestaurantId,
        assignment.BranchId
    };

    private static string[] PermissionKeys(OrganizationRole role) =>
        role.Permissions
            .Select(permission => permission.PermissionKey)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static void ValidateScopeShape(
        MembershipRoleScopeType scopeType,
        Guid? restaurantId,
        Guid? branchId)
    {
        var isValid = scopeType switch
        {
            MembershipRoleScopeType.Organization => restaurantId is null && branchId is null,
            MembershipRoleScopeType.Restaurant => restaurantId is not null && branchId is null,
            MembershipRoleScopeType.Branch => restaurantId is null && branchId is not null,
            _ => false
        };

        if (!isValid)
        {
            throw Invalid("El tipo de ámbito y los recursos no coinciden.");
        }
    }

    private static bool ScopesOverlap(
        MembershipRoleAssignment first,
        MembershipRoleAssignment second,
        IReadOnlyDictionary<Guid, Guid> branchRestaurantIds)
    {
        if (first.OrganizationId != second.OrganizationId)
        {
            return false;
        }

        if (first.ScopeType == MembershipRoleScopeType.Organization
            || second.ScopeType == MembershipRoleScopeType.Organization)
        {
            return true;
        }

        if (first.ScopeType == MembershipRoleScopeType.Restaurant
            && second.ScopeType == MembershipRoleScopeType.Restaurant)
        {
            return first.RestaurantId == second.RestaurantId;
        }

        if (first.ScopeType == MembershipRoleScopeType.Branch
            && second.ScopeType == MembershipRoleScopeType.Branch)
        {
            return first.BranchId == second.BranchId;
        }

        var restaurantAssignment = first.ScopeType == MembershipRoleScopeType.Restaurant
            ? first
            : second;
        var branchAssignment = first.ScopeType == MembershipRoleScopeType.Branch
            ? first
            : second;

        return restaurantAssignment.ScopeType == MembershipRoleScopeType.Restaurant
            && branchAssignment.ScopeType == MembershipRoleScopeType.Branch
            && branchRestaurantIds[branchAssignment.BranchId!.Value] == restaurantAssignment.RestaurantId;
    }

    private static bool MixesAuditAndWrite(
        IReadOnlyCollection<string> firstRoleKeys,
        IReadOnlyCollection<string> secondRoleKeys) =>
        (IsAuditOnlyRole(firstRoleKeys) && HasWritePermission(secondRoleKeys))
        || (IsAuditOnlyRole(secondRoleKeys) && HasWritePermission(firstRoleKeys));

    private static bool IsAuditOnlyRole(IReadOnlyCollection<string> permissionKeys) =>
        permissionKeys.Any(IsReportOrAuditRead)
        && permissionKeys.All(IsReadPermission);

    private static bool HasWritePermission(IReadOnlyCollection<string> permissionKeys) =>
        permissionKeys.Any(permissionKey => !IsReadPermission(permissionKey));

    private static bool IsReportOrAuditRead(string permissionKey) =>
        permissionKey.StartsWith("reports.", StringComparison.Ordinal)
        || string.Equals(permissionKey, AuditOperationsRead, StringComparison.Ordinal);

    private static bool IsReadPermission(string permissionKey) =>
        permissionKey.EndsWith(".read", StringComparison.Ordinal);

    private static RbacDomainException AuditWriteConflict() =>
        Conflict("Un rol Auditor/consulta no puede combinarse con permisos de escritura en ámbitos solapados.");

    private static RbacDomainException Invalid(string message) =>
        new(RbacDomainFailure.InvalidInput, message);

    private static RbacDomainException NotFound(string message) =>
        new(RbacDomainFailure.NotFound, message);

    private static RbacDomainException Conflict(string message) =>
        new(RbacDomainFailure.Conflict, message);
}

using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;

namespace Naac.Api.Platform;

public static class PlatformAdminInvitationEndpoints
{
    private const string PlatformAdminTemplateCode = "platform-admin";
    private const string InvitationSubjectType = "PlatformAdminInvitation";
    private const string UserSubjectType = "NaacUser";
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromHours(48);

    public static IEndpointRouteBuilder MapPlatformAdminInvitationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var administration = endpoints.MapGroup("/api/platform").RequireAuthorization();
        administration.MapGet("/administrators", ListAdministratorsAsync);
        administration.MapGet("/admin-invitations", ListInvitationsAsync);
        var administrationWrites = administration.AddEndpointFilter(
            MapDatabaseConflictAsync);
        administrationWrites.MapPost("/admin-invitations", CreateInvitationAsync);
        administrationWrites.MapDelete(
            "/admin-invitations/{invitationId:guid}",
            RevokeInvitationAsync);
        administrationWrites.MapDelete(
            "/administrators/{userId:guid}",
            RevokeAdministratorAsync);

        var acceptance = endpoints.MapGroup("/api/auth/platform/admin-invitations");
        acceptance.MapGet("/{token}", GetInvitationAsync);
        acceptance.AddEndpointFilter(MapDatabaseConflictAsync)
            .MapPost("/{token}/accept", AcceptInvitationAsync);
        return endpoints;
    }

    private static async ValueTask<object?> MapDatabaseConflictAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return Results.Conflict(new
            {
                error = "Otro cambio coincidente impidió completar la operación."
            });
        }
    }

    private static async Task<IResult> ListAdministratorsAsync(
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.IsPlatformAdminAsync(context.User, cancellationToken))
        {
            return Results.Forbid();
        }

        var administrators = await db.UserPlatformRoleTemplateAssignments
            .AsNoTracking()
            .Where(assignment => assignment.RoleTemplate.Code == PlatformAdminTemplateCode)
            .OrderBy(assignment => assignment.User.DisplayName)
            .ThenBy(assignment => assignment.User.Email)
            .Select(assignment => new PlatformAdministratorResponse(
                assignment.User.Id,
                assignment.User.Email!,
                assignment.User.DisplayName,
                assignment.User.Status.ToString(),
                assignment.AssignedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(administrators);
    }

    private static async Task<IResult> ListInvitationsAsync(
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.IsPlatformAdminAsync(context.User, cancellationToken))
        {
            return Results.Forbid();
        }

        var now = DateTime.UtcNow;
        var invitations = await db.PlatformAdminInvitations
            .AsNoTracking()
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .Select(invitation => new PlatformAdminInvitationListResponse(
                invitation.PlatformAdminInvitationId,
                invitation.Email,
                invitation.DisplayName,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                invitation.AcceptedAtUtc,
                invitation.RevokedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(invitations.Select(invitation => invitation with
        {
            Status = InvitationStatus(
                invitation.AcceptedAtUtc,
                invitation.RevokedAtUtc,
                invitation.ExpiresAtUtc,
                now)
        }));
    }

    private static async Task<IResult> CreateInvitationAsync(
        PlatformAdminInvitationRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        ILookupNormalizer normalizer,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.IsPlatformAdminAsync(context.User, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalizeInvitation(request, normalizer, out var normalized, out var error))
        {
            return Results.BadRequest(new { error });
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        if (!TryGetAngularOrigin(configuration, out var angularOrigin))
        {
            throw new InvalidOperationException(
                "Configure Cors:AngularOrigin with the trusted Angular origin.");
        }

        var now = DateTime.UtcNow;
        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = WebEncoders.Base64UrlEncode(tokenBytes);
        var invitation = new PlatformAdminInvitation
        {
            PlatformAdminInvitationId = Guid.NewGuid(),
            Email = normalized!.Email,
            NormalizedEmail = normalized.NormalizedEmail,
            DisplayName = normalized.DisplayName,
            TokenHash = SHA256.HashData(tokenBytes),
            CreatedByUserId = actorUserId.Value,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(InvitationLifetime)
        };

        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        var hasPlatformAdmin = await db.UserPlatformRoleTemplateAssignments
            .AsNoTracking()
            .AnyAsync(assignment =>
                assignment.RoleTemplate.Code == PlatformAdminTemplateCode
                && assignment.User.NormalizedEmail == normalized.NormalizedEmail,
                cancellationToken);
        if (hasPlatformAdmin)
        {
            return Results.Conflict(new
            {
                error = "Esta cuenta ya tiene asignado el rol de administrador de plataforma."
            });
        }

        var unresolvedInvitations = await db.PlatformAdminInvitations
            .Where(item =>
                item.NormalizedEmail == normalized.NormalizedEmail
                && item.AcceptedAtUtc == null
                && item.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        if (unresolvedInvitations.Any(item => item.ExpiresAtUtc > now))
        {
            return Results.Conflict(new
            {
                error = "Ya existe una invitación vigente para este correo."
            });
        }

        var renewed = unresolvedInvitations.Count > 0;
        foreach (var expiredInvitation in unresolvedInvitations)
        {
            expiredInvitation.RevokedAtUtc = now;
        }

        db.PlatformAdminInvitations.Add(invitation);
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            renewed
                ? "platform.admin-invitation.renewed"
                : "platform.admin-invitation.created",
            InvitationSubjectType,
            invitation.PlatformAdminInvitationId,
            new { normalizedEmail = invitation.NormalizedEmail },
            now));

        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        var acceptanceUrl = $"{angularOrigin}/platform/accept-invitation?token="
            + Uri.EscapeDataString(token);
        return Results.Created(
            $"/api/platform/admin-invitations/{invitation.PlatformAdminInvitationId}",
            new PlatformAdminInvitationCreatedResponse(
                invitation.PlatformAdminInvitationId,
                invitation.Email,
                invitation.DisplayName,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                renewed ? "Renewed" : "Created",
                acceptanceUrl));
    }

    private static async Task<IResult> RevokeInvitationAsync(
        Guid invitationId,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.IsPlatformAdminAsync(context.User, cancellationToken))
        {
            return Results.Forbid();
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        var invitation = await db.PlatformAdminInvitations
            .SingleOrDefaultAsync(
                item => item.PlatformAdminInvitationId == invitationId,
                cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null)
        {
            return Results.NotFound();
        }
        if (invitation.AcceptedAtUtc is not null
            || invitation.RevokedAtUtc is not null
            || invitation.ExpiresAtUtc <= now)
        {
            return Results.Conflict(new { error = "La invitación ya no está pendiente." });
        }

        invitation.RevokedAtUtc = now;
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            "platform.admin-invitation.revoked",
            InvitationSubjectType,
            invitation.PlatformAdminInvitationId,
            new { normalizedEmail = invitation.NormalizedEmail },
            now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeAdministratorAsync(
        Guid userId,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.IsPlatformAdminAsync(context.User, cancellationToken))
        {
            return Results.Forbid();
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        var assignment = await db.UserPlatformRoleTemplateAssignments
            .SingleOrDefaultAsync(
                item => item.UserId == userId
                    && item.RoleTemplate.Code == PlatformAdminTemplateCode,
                cancellationToken);
        if (assignment is null)
        {
            return Results.NotFound();
        }

        var activeAdministratorCount = await db.UserPlatformRoleTemplateAssignments
            .CountAsync(item =>
                item.RoleTemplate.Code == PlatformAdminTemplateCode
                && item.User.Status == NaacUserStatus.Active,
                cancellationToken);
        if (activeAdministratorCount <= (assignment.User.Status == NaacUserStatus.Active ? 1 : 0))
        {
            return Results.Conflict(new
            {
                error = "No se puede retirar la asignación del último administrador activo."
            });
        }

        db.UserPlatformRoleTemplateAssignments.Remove(assignment);
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            "platform.admin.revoked",
            UserSubjectType,
            userId,
            new { userId },
            DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> GetInvitationAsync(
        string token,
        NaacDbContext db,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return Results.NotFound();
        }

        var invitation = await db.PlatformAdminInvitations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (invitation is null)
        {
            return Results.NotFound();
        }

        return Results.Ok(new PlatformAdminInvitationDetailsResponse(
            invitation.Email,
            invitation.DisplayName,
            invitation.AcceptedAtUtc is null
                && invitation.RevokedAtUtc is null
                && invitation.ExpiresAtUtc > DateTime.UtcNow));
    }

    private static async Task<IResult> AcceptInvitationAsync(
        string token,
        PlatformAdminInvitationAcceptRequest request,
        HttpContext context,
        NaacDbContext db,
        UserManager<NaacUser> userManager,
        SignInManager<NaacUser> signInManager,
        ILookupNormalizer normalizer,
        RbacRoleService roleService,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return InvalidOrResolvedInvitation();
        }

        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);

        var invitation = await db.PlatformAdminInvitations
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null
            || invitation.AcceptedAtUtc is not null
            || invitation.RevokedAtUtc is not null
            || invitation.ExpiresAtUtc <= now)
        {
            return InvalidOrResolvedInvitation();
        }

        var existingUser = await db.Users
            .SingleOrDefaultAsync(
                item => item.NormalizedEmail == invitation.NormalizedEmail,
                cancellationToken);
        NaacUser user;
        var createdNewUser = existingUser is null;
        if (existingUser is not null)
        {
            var sessionUser = await userManager.GetUserAsync(context.User);
            if (sessionUser is null
                || sessionUser.Status != NaacUserStatus.Active
                || normalizer.NormalizeEmail(sessionUser.Email) != invitation.NormalizedEmail
                || sessionUser.Id != existingUser.Id)
            {
                return Results.Forbid();
            }

            user = existingUser;
        }
        else
        {
            if (string.IsNullOrEmpty(request.Password))
            {
                return Results.BadRequest(new { error = "La contraseña es obligatoria para una cuenta nueva." });
            }

            user = new NaacUser
            {
                Id = Guid.NewGuid(),
                UserName = invitation.Email,
                Email = invitation.Email,
                DisplayName = invitation.DisplayName,
                Status = NaacUserStatus.Active,
                EmailConfirmed = false,
                LockoutEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var createResult = await userManager.CreateAsync(user, request.Password);
            if (!createResult.Succeeded)
            {
                if (createResult.Errors.Any(error =>
                        error.Code is "DuplicateEmail" or "DuplicateUserName"))
                {
                    return Results.Conflict(new { error = "La cuenta ya existe." });
                }

                return Results.BadRequest(new
                {
                    error = string.Join("; ", createResult.Errors.Select(error => error.Description))
                });
            }
        }

        var platformAdminTemplateId = await db.RoleTemplates
            .Where(template => template.Code == PlatformAdminTemplateCode)
            .Select(template => (Guid?)template.RoleTemplateId)
            .SingleOrDefaultAsync(cancellationToken);
        if (platformAdminTemplateId is null)
        {
            throw new InvalidOperationException("The platform-admin role template is not configured.");
        }

        var alreadyAdministrator = await db.UserPlatformRoleTemplateAssignments
            .AnyAsync(assignment =>
                assignment.UserId == user.Id
                && assignment.RoleTemplateId == platformAdminTemplateId.Value,
                cancellationToken);
        if (alreadyAdministrator)
        {
            return Results.Conflict(new
            {
                error = "La cuenta ya tiene asignado el rol de administrador de plataforma."
            });
        }

        await roleService.AssignPlatformRoleTemplateAsync(
            user.Id,
            platformAdminTemplateId.Value,
            invitation.CreatedByUserId,
            cancellationToken);

        invitation.AcceptedAtUtc = now;
        invitation.AcceptedByUserId = user.Id;
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            user.Id,
            "platform.admin-invitation.accepted",
            InvitationSubjectType,
            invitation.PlatformAdminInvitationId,
            new { normalizedEmail = invitation.NormalizedEmail },
            now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        if (createdNewUser)
        {
            await signInManager.SignInAsync(user, isPersistent: false);
        }

        return Results.NoContent();
    }

    private static IResult InvalidOrResolvedInvitation() =>
        Results.Conflict(new { error = "La invitación no es válida o ya fue resuelta." });

    private static async Task<IDbContextTransaction?> BeginSerializableTransactionAsync(
        NaacDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken)
            : null;

    private static bool TryNormalizeInvitation(
        PlatformAdminInvitationRequest request,
        ILookupNormalizer normalizer,
        out NormalizedInvitation? normalized,
        out string? error)
    {
        var email = request.Email?.Trim();
        var displayName = request.DisplayName?.Trim();
        var normalizedEmail = email is null ? null : normalizer.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(email)
            || email.Length > 256
            || !new EmailAddressAttribute().IsValid(email)
            || string.IsNullOrWhiteSpace(normalizedEmail)
            || normalizedEmail.Length > 256)
        {
            normalized = null;
            error = "Indica un correo electrónico válido de hasta 256 caracteres.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120)
        {
            normalized = null;
            error = "Indica un nombre visible de hasta 120 caracteres.";
            return false;
        }

        normalized = new NormalizedInvitation(email, normalizedEmail, displayName);
        error = null;
        return true;
    }

    private static bool TryHashToken(string token, out byte[] tokenHash)
    {
        tokenHash = [];
        try
        {
            var tokenBytes = WebEncoders.Base64UrlDecode(token);
            if (tokenBytes.Length != 32)
            {
                return false;
            }

            tokenHash = SHA256.HashData(tokenBytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryGetAngularOrigin(
        IConfiguration configuration,
        out string angularOrigin)
    {
        var configuredOrigin = configuration["Cors:AngularOrigin"];
        if (Uri.TryCreate(configuredOrigin, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath == "/"
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment))
        {
            angularOrigin = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            return true;
        }

        angularOrigin = string.Empty;
        return false;
    }

    private static Guid? GetActorUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? userId
            : null;

    private static PlatformAuditEvent CreateAuditEvent(
        Guid actorUserId,
        string actionCode,
        string subjectType,
        Guid subjectId,
        object details,
        DateTime occurredAtUtc) =>
        new()
        {
            AuditEventId = Guid.NewGuid(),
            ActorUserId = actorUserId,
            ActionCode = actionCode,
            SubjectType = subjectType,
            SubjectId = subjectId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = JsonSerializer.Serialize(details)
        };

    private static string InvitationStatus(
        DateTime? acceptedAtUtc,
        DateTime? revokedAtUtc,
        DateTime expiresAtUtc,
        DateTime now) =>
        acceptedAtUtc is not null
            ? "Accepted"
            : revokedAtUtc is not null
                ? "Revoked"
                : expiresAtUtc <= now
                    ? "Expired"
                    : "Pending";

    private sealed record NormalizedInvitation(
        string Email,
        string NormalizedEmail,
        string DisplayName);
}

public sealed record PlatformAdminInvitationRequest(string? Email, string? DisplayName);

public sealed record PlatformAdminInvitationAcceptRequest(string? Password);

public sealed record PlatformAdministratorResponse(
    Guid UserId,
    string Email,
    string DisplayName,
    string Status,
    DateTime AssignedAtUtc);

public sealed record PlatformAdminInvitationListResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? RevokedAtUtc,
    string Status = "");

public sealed record PlatformAdminInvitationCreatedResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    string Status,
    string AcceptanceUrl);

public sealed record PlatformAdminInvitationDetailsResponse(
    string Email,
    string DisplayName,
    bool IsValid);

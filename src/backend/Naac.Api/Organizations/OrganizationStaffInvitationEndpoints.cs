using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Organizations;

public static class OrganizationStaffInvitationEndpoints
{
    private const string MembershipsManage = "memberships.manage";
    private const string SubjectType = nameof(OrganizationStaffInvitation);
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromHours(48);

    public static IEndpointRouteBuilder MapOrganizationStaffInvitationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var management = endpoints
            .MapGroup("/api/organizations/{organizationId:guid}/staff-invitations")
            .RequireAuthorization();
        management.MapGet("", ListInvitationsAsync);

        var writes = management.AddEndpointFilter(MapDatabaseConflictAsync);
        writes.MapPost("", CreateInvitationAsync);
        writes.MapDelete("/{invitationId:guid}", RevokeInvitationAsync);
        writes.MapPost("/{invitationId:guid}/resend", ResendInvitationAsync);

        var acceptance = endpoints
            .MapGroup("/api/auth/organization-staff-invitations")
            .AllowAnonymous();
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
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La invitación cambió durante la operación." });
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return Results.Conflict(new { error = "La invitación cambió durante la operación." });
        }
    }

    private static async Task<IResult> ListInvitationsAsync(
        Guid organizationId,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasMembershipsManageAsync(
                context.User,
                organizationId,
                permissionResolver,
                cancellationToken))
        {
            return Results.Forbid();
        }

        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(organizationId);
        var now = DateTime.UtcNow;
        var rows = await db.OrganizationStaffInvitations
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenBy(item => item.OrganizationStaffInvitationId)
            .Select(item => new InvitationStateProjection(
                item.OrganizationStaffInvitationId,
                item.Email,
                item.DisplayName,
                item.CreatedAtUtc,
                item.ExpiresAtUtc,
                item.AcceptedAtUtc,
                item.RevokedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(rows.Select(item => new OrganizationStaffInvitationListResponse(
            item.InvitationId,
            item.Email,
            item.DisplayName,
            item.CreatedAtUtc,
            item.ExpiresAtUtc,
            InvitationStatus(item.AcceptedAtUtc, item.RevokedAtUtc, item.ExpiresAtUtc, now))));
    }

    private static async Task<IResult> CreateInvitationAsync(
        Guid organizationId,
        OrganizationStaffInvitationRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        ILookupNormalizer normalizer,
        IConfiguration configuration,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasMembershipsManageAsync(
                context.User,
                organizationId,
                permissionResolver,
                cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalizeInvitation(request, normalizer, out var input, out var error))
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
        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(organizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db,
            cancellationToken);

        var organization = await db.Organizations.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId,
            cancellationToken);
        if (organization is null || organization.Status != OrganizationStatus.Active)
        {
            return Results.NotFound();
        }

        var now = DateTime.UtcNow;
        var existingUser = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.NormalizedEmail == input!.NormalizedEmail,
                cancellationToken);
        if (existingUser is not null && await db.OrganizationMemberships
                .AnyAsync(item => item.OrganizationId == organizationId
                    && item.UserId == existingUser.Id
                    && item.Status != OrganizationMembershipStatus.Revoked,
                    cancellationToken))
        {
            return Results.Conflict(new
            {
                error = "La identidad ya tiene una membresía activa o suspendida en esta organización."
            });
        }

        var unresolved = await db.OrganizationStaffInvitations
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == organizationId
                && item.NormalizedEmail == input!.NormalizedEmail
                && item.AcceptedAtUtc == null
                && item.RevokedAtUtc == null,
                cancellationToken);
        if (unresolved is not null && unresolved.ExpiresAtUtc > now)
        {
            return Results.Conflict(new { error = "Ya existe una invitación pendiente para ese correo." });
        }

        if (unresolved is not null)
        {
            unresolved.RevokedAtUtc = now;
            AddAuditEvent(
                db,
                actorUserId.Value,
                organizationId,
                unresolved.OrganizationStaffInvitationId,
                "organization.staff-invitation.renewed",
                now);
        }

        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = WebEncoders.Base64UrlEncode(tokenBytes);
        var invitation = NewInvitation(
            organizationId,
            actorUserId.Value,
            input!,
            SHA256.HashData(tokenBytes),
            now);
        db.OrganizationStaffInvitations.Add(invitation);
        db.OrganizationStaffInvitationTokenLookups.Add(
            new OrganizationStaffInvitationTokenLookup
            {
                TokenHash = invitation.TokenHash,
                OrganizationId = organizationId,
                OrganizationStaffInvitationId = invitation.OrganizationStaffInvitationId
            });
        AddAuditEvent(
            db,
            actorUserId.Value,
            organizationId,
            invitation.OrganizationStaffInvitationId,
            "organization.staff-invitation.created",
            now);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        var acceptanceUrl = BuildAcceptanceUrl(angularOrigin, token);
        return Results.Created(
            $"/api/organizations/{organizationId}/staff-invitations/{invitation.OrganizationStaffInvitationId}",
            new OrganizationStaffInvitationCreatedResponse(
                invitation.OrganizationStaffInvitationId,
                invitation.Email,
                invitation.DisplayName,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                unresolved is null ? "Created" : "Renewed",
                acceptanceUrl));
    }

    private static async Task<IResult> RevokeInvitationAsync(
        Guid organizationId,
        Guid invitationId,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasMembershipsManageAsync(
                context.User,
                organizationId,
                permissionResolver,
                cancellationToken))
        {
            return Results.Forbid();
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }
        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(organizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db,
            cancellationToken);
        var invitation = await db.OrganizationStaffInvitations.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.OrganizationStaffInvitationId == invitationId,
            cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null)
        {
            return Results.NotFound();
        }
        if (!IsPending(invitation, now))
        {
            return Results.Conflict(new { error = "La invitación ya no está pendiente." });
        }

        invitation.RevokedAtUtc = now;
        AddAuditEvent(
            db,
            actorUserId.Value,
            organizationId,
            invitationId,
            "organization.staff-invitation.revoked",
            now);
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ResendInvitationAsync(
        Guid organizationId,
        Guid invitationId,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        IConfiguration configuration,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasMembershipsManageAsync(
                context.User,
                organizationId,
                permissionResolver,
                cancellationToken))
        {
            return Results.Forbid();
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
        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(organizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db,
            cancellationToken);
        var organization = await db.Organizations.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId,
            cancellationToken);
        if (organization is null || organization.Status != OrganizationStatus.Active)
        {
            return Results.NotFound();
        }

        var previous = await db.OrganizationStaffInvitations.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.OrganizationStaffInvitationId == invitationId,
            cancellationToken);
        if (previous is null)
        {
            return Results.NotFound();
        }
        if (previous.AcceptedAtUtc is not null)
        {
            return Results.Conflict(new { error = "La invitación ya fue aceptada." });
        }

        var now = DateTime.UtcNow;
        var otherUnresolved = await db.OrganizationStaffInvitations
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == organizationId
                && item.NormalizedEmail == previous.NormalizedEmail
                && item.OrganizationStaffInvitationId != invitationId
                && item.AcceptedAtUtc == null
                && item.RevokedAtUtc == null,
                cancellationToken);
        if (otherUnresolved is not null && otherUnresolved.ExpiresAtUtc > now)
        {
            return Results.Conflict(new { error = "Ya existe una invitación pendiente para ese correo." });
        }
        if (otherUnresolved is not null)
        {
            otherUnresolved.RevokedAtUtc = now;
            AddAuditEvent(
                db,
                actorUserId.Value,
                organizationId,
                otherUnresolved.OrganizationStaffInvitationId,
                "organization.staff-invitation.renewed",
                now);
        }

        if (previous.RevokedAtUtc is null)
        {
            previous.RevokedAtUtc = now;
        }
        AddAuditEvent(
            db,
            actorUserId.Value,
            organizationId,
            invitationId,
            "organization.staff-invitation.resent",
            now);

        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = WebEncoders.Base64UrlEncode(tokenBytes);
        var input = new NormalizedInvitation(
            previous.Email,
            previous.NormalizedEmail,
            previous.DisplayName);
        var invitation = NewInvitation(
            organizationId,
            actorUserId.Value,
            input,
            SHA256.HashData(tokenBytes),
            now);
        db.OrganizationStaffInvitations.Add(invitation);
        db.OrganizationStaffInvitationTokenLookups.Add(
            new OrganizationStaffInvitationTokenLookup
            {
                TokenHash = invitation.TokenHash,
                OrganizationId = organizationId,
                OrganizationStaffInvitationId = invitation.OrganizationStaffInvitationId
            });
        AddAuditEvent(
            db,
            actorUserId.Value,
            organizationId,
            invitation.OrganizationStaffInvitationId,
            "organization.staff-invitation.created",
            now);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        return Results.Created(
            $"/api/organizations/{organizationId}/staff-invitations/{invitation.OrganizationStaffInvitationId}",
            new OrganizationStaffInvitationCreatedResponse(
                invitation.OrganizationStaffInvitationId,
                invitation.Email,
                invitation.DisplayName,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                "Renewed",
                BuildAcceptanceUrl(angularOrigin, token)));
    }

    private static async Task<IResult> GetInvitationAsync(
        string token,
        NaacDbContext db,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return InvalidInvitation();
        }

        var lookup = await db.OrganizationStaffInvitationTokenLookups
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (lookup is null)
        {
            return InvalidInvitation();
        }

        tenantContext.SetValidatedOrganizationFromInvitationToken(lookup.OrganizationId);
        var invitation = await db.OrganizationStaffInvitations
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == lookup.OrganizationId
                && item.OrganizationStaffInvitationId == lookup.OrganizationStaffInvitationId,
                cancellationToken);
        if (invitation is null
            || !TokenHashMatches(invitation.TokenHash, tokenHash)
            || !IsPending(invitation, DateTime.UtcNow))
        {
            return InvalidInvitation();
        }

        var organizationIsActive = await db.Organizations.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == lookup.OrganizationId
                && item.Status == OrganizationStatus.Active,
                cancellationToken);
        if (!organizationIsActive)
        {
            return InvalidInvitation();
        }

        return Results.Ok(new OrganizationStaffInvitationDetailsResponse(
            invitation.Email,
            invitation.DisplayName,
            IsPending: true));
    }

    private static async Task<IResult> AcceptInvitationAsync(
        string token,
        OrganizationStaffInvitationAcceptRequest request,
        HttpContext context,
        NaacDbContext db,
        UserManager<NaacUser> userManager,
        SignInManager<NaacUser> signInManager,
        ILookupNormalizer normalizer,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return InvalidInvitation();
        }

        var lookup = await db.OrganizationStaffInvitationTokenLookups
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (lookup is null)
        {
            return InvalidInvitation();
        }

        tenantContext.SetValidatedOrganizationFromInvitationToken(lookup.OrganizationId);
        var preview = await db.OrganizationStaffInvitations
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == lookup.OrganizationId
                && item.OrganizationStaffInvitationId == lookup.OrganizationStaffInvitationId,
                cancellationToken);
        if (preview is null
            || !TokenHashMatches(preview.TokenHash, tokenHash)
            || !IsPending(preview, DateTime.UtcNow)
            || !await IsActiveOrganizationAsync(
                db,
                lookup.OrganizationId,
                cancellationToken))
        {
            return InvalidInvitation();
        }

        var existingUser = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.NormalizedEmail == preview.NormalizedEmail,
                cancellationToken);
        var sessionUser = await userManager.GetUserAsync(context.User);
        var isNewUser = existingUser is null;
        Guid userId;
        if (existingUser is not null)
        {
            if (existingUser.Status != NaacUserStatus.Active)
            {
                return Results.Conflict(new { error = "La invitación no puede aceptarse con esta identidad." });
            }
            if (sessionUser is null
                || sessionUser.Status != NaacUserStatus.Active
                || sessionUser.Id != existingUser.Id
                || !string.Equals(
                    normalizer.NormalizeEmail(sessionUser.Email),
                    preview.NormalizedEmail,
                    StringComparison.Ordinal))
            {
                return Results.Forbid();
            }

            userId = existingUser.Id;
        }
        else
        {
            if (context.User.Identity?.IsAuthenticated == true)
            {
                return Results.Forbid();
            }
            if (string.IsNullOrEmpty(request.Password))
            {
                return Results.BadRequest(new
                {
                    error = "La contraseña es obligatoria para una cuenta nueva."
                });
            }

            userId = Guid.NewGuid();
        }

        tenantContext.SetUser(userId);
        tenantContext.SetValidatedOrganizationFromInvitationToken(lookup.OrganizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db,
            cancellationToken);

        var invitation = await db.OrganizationStaffInvitations
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == lookup.OrganizationId
                && item.OrganizationStaffInvitationId == lookup.OrganizationStaffInvitationId,
                cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null
            || !TokenHashMatches(invitation.TokenHash, tokenHash)
            || !IsPending(invitation, now))
        {
            return InvalidInvitation();
        }

        var organizationIsActive = await IsActiveOrganizationAsync(
            db,
            lookup.OrganizationId,
            cancellationToken);
        if (!organizationIsActive)
        {
            return InvalidInvitation();
        }

        var currentEmailIdentity = await db.Users.SingleOrDefaultAsync(
            item => item.NormalizedEmail == invitation.NormalizedEmail,
            cancellationToken);
        if (isNewUser)
        {
            if (currentEmailIdentity is not null)
            {
                return Results.Conflict(new { error = "La identidad invitada cambió durante la aceptación." });
            }
        }
        else if (currentEmailIdentity is null
            || currentEmailIdentity.Id != userId
            || currentEmailIdentity.Status != NaacUserStatus.Active)
        {
            return Results.Forbid();
        }

        var existingMembership = await db.OrganizationMemberships.SingleOrDefaultAsync(
            item => item.OrganizationId == invitation.OrganizationId
                && item.UserId == userId,
            cancellationToken);
        if (existingMembership is not null
            && existingMembership.Status != OrganizationMembershipStatus.Revoked)
        {
            return Results.Conflict(new
            {
                error = "Ya existe una membresía activa o suspendida para esta identidad y organización."
            });
        }

        NaacUser user;
        if (isNewUser)
        {
            user = new NaacUser
            {
                Id = userId,
                UserName = invitation.Email,
                Email = invitation.Email,
                DisplayName = invitation.DisplayName,
                Status = NaacUserStatus.Active,
                EmailConfirmed = false,
                LockoutEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var createResult = await userManager.CreateAsync(user, request.Password!);
            if (!createResult.Succeeded)
            {
                if (createResult.Errors.Any(error =>
                        error.Code is "DuplicateEmail" or "DuplicateUserName"))
                {
                    return Results.Conflict(new { error = "La identidad invitada cambió durante la aceptación." });
                }

                return Results.BadRequest(new
                {
                    error = string.Join("; ", createResult.Errors.Select(error => error.Description))
                });
            }
        }
        else
        {
            user = currentEmailIdentity!;
        }

        if (existingMembership is null)
        {
            db.OrganizationMemberships.Add(new OrganizationMembership
            {
                MembershipId = Guid.NewGuid(),
                OrganizationId = invitation.OrganizationId,
                UserId = user.Id,
                Status = OrganizationMembershipStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
        }
        else
        {
            // A fresh invitation may restore a revoked membership, but old grants
            // must not become effective again without a new explicit role assignment.
            db.MembershipRoleAssignments.RemoveRange(
                await db.MembershipRoleAssignments
                    .Where(item => item.MembershipId == existingMembership.MembershipId
                        && item.OrganizationId == invitation.OrganizationId)
                    .ToListAsync(cancellationToken));
            existingMembership.Status = OrganizationMembershipStatus.Active;
            existingMembership.RevokedAtUtc = null;
            existingMembership.UpdatedAtUtc = now;
            AddAuditEvent(
                db,
                user.Id,
                lookup.OrganizationId,
                existingMembership.MembershipId,
                "organization.membership.reactivated-by-invitation",
                now);
        }
        invitation.AcceptedAtUtc = now;
        invitation.AcceptedByUserId = user.Id;
        AddAuditEvent(
            db,
            user.Id,
            lookup.OrganizationId,
            invitation.OrganizationStaffInvitationId,
            "organization.staff-invitation.accepted",
            now);
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        if (isNewUser)
        {
            await signInManager.SignInAsync(user, isPersistent: false);
        }

        return Results.NoContent();
    }

    private static async Task<bool> HasMembershipsManageAsync(
        ClaimsPrincipal principal,
        Guid organizationId,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken) =>
        await permissionResolver.HasOrganizationPermissionAsync(
            principal,
            MembershipsManage,
            new OrganizationPermissionContext(
                organizationId,
                new OrganizationAuthorizationResource(organizationId)),
            cancellationToken);

    private static async Task<bool> IsActiveOrganizationAsync(
        NaacDbContext db,
        Guid organizationId,
        CancellationToken cancellationToken) =>
        await db.Organizations.AsNoTracking().AnyAsync(
            item => item.OrganizationId == organizationId
                && item.Status == OrganizationStatus.Active,
            cancellationToken);

    private static bool TryNormalizeInvitation(
        OrganizationStaffInvitationRequest request,
        ILookupNormalizer normalizer,
        out NormalizedInvitation? invitation,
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
            invitation = null;
            error = "Indica un correo electrónico válido de hasta 256 caracteres.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120)
        {
            invitation = null;
            error = "Indica un nombre visible de hasta 120 caracteres.";
            return false;
        }

        invitation = new NormalizedInvitation(email, normalizedEmail, displayName);
        error = null;
        return true;
    }

    private static OrganizationStaffInvitation NewInvitation(
        Guid organizationId,
        Guid actorUserId,
        NormalizedInvitation input,
        byte[] tokenHash,
        DateTime now) =>
        new()
        {
            OrganizationId = organizationId,
            OrganizationStaffInvitationId = Guid.NewGuid(),
            Email = input.Email,
            NormalizedEmail = input.NormalizedEmail,
            DisplayName = input.DisplayName,
            TokenHash = tokenHash,
            CreatedByUserId = actorUserId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(InvitationLifetime)
        };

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

    private static bool TokenHashMatches(byte[] storedHash, byte[] requestedHash) =>
        storedHash.Length == requestedHash.Length
        && CryptographicOperations.FixedTimeEquals(storedHash, requestedHash);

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

    private static string BuildAcceptanceUrl(string angularOrigin, string token) =>
        $"{angularOrigin}/organization-staff-invitation?token={Uri.EscapeDataString(token)}";

    private static bool IsPending(OrganizationStaffInvitation invitation, DateTime now) =>
        invitation.AcceptedAtUtc is null
        && invitation.RevokedAtUtc is null
        && invitation.ExpiresAtUtc > now;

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

    private static IResult InvalidInvitation() => Results.NotFound();

    private static Guid? GetActorUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? userId
            : null;

    private static void AddAuditEvent(
        NaacDbContext db,
        Guid actorUserId,
        Guid organizationId,
        Guid invitationId,
        string actionCode,
        DateTime occurredAtUtc)
    {
        db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            OrganizationId = organizationId,
            ActorUserId = actorUserId,
            ActionCode = actionCode,
            SubjectType = SubjectType,
            SubjectId = invitationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = JsonSerializer.Serialize(new
            {
                source = "organization-staff-invitation"
            })
        });
    }

    private static async Task<IDbContextTransaction?> BeginSerializableTransactionAsync(
        NaacDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken)
            : null;

    private static async Task CommitAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private sealed record NormalizedInvitation(
        string Email,
        string NormalizedEmail,
        string DisplayName);

    private sealed record InvitationStateProjection(
        Guid InvitationId,
        string Email,
        string DisplayName,
        DateTime CreatedAtUtc,
        DateTime ExpiresAtUtc,
        DateTime? AcceptedAtUtc,
        DateTime? RevokedAtUtc);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationStaffInvitationRequest(string? Email, string? DisplayName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationStaffInvitationAcceptRequest(string? Password);

public sealed record OrganizationStaffInvitationListResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    string Status);

public sealed record OrganizationStaffInvitationCreatedResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    string Status,
    string AcceptanceUrl);

public sealed record OrganizationStaffInvitationDetailsResponse(
    string Email,
    string DisplayName,
    bool IsPending);

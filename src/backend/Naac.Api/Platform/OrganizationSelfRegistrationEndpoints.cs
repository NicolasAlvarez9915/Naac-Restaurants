using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Platform;

public static class OrganizationSelfRegistrationEndpoints
{
    public const string RateLimitPolicyName = "organization-self-registration";

    private const string PlatformAdminTemplateCode = "platform-admin";
    private const string OrganizationAdminTemplateCode = "organization-admin";
    private const string RegistrationSubjectType = nameof(Organization);
    private const string GenericIdentityError =
        "No se pudo completar el registro con esas credenciales. Revisa los datos e inténtalo nuevamente.";
    private const string GenericConflictError =
        "No se pudo completar el registro. Inténtalo nuevamente.";

    public static IEndpointRouteBuilder MapOrganizationSelfRegistrationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/auth/organization-registrations")
            .AllowAnonymous()
            .AddEndpointFilter(MapDatabaseConflictAsync)
            .MapPost("", CreateRegistrationAsync)
            .RequireRateLimiting(RateLimitPolicyName);

        return endpoints;
    }

    private static async Task<IResult> CreateRegistrationAsync(
        OrganizationSelfRegistrationRequest request,
        HttpContext context,
        NaacDbContext db,
        UserManager<NaacUser> userManager,
        SignInManager<NaacUser> signInManager,
        ILookupNormalizer normalizer,
        RbacRoleService roleService,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeOrganization(request, out var organizationData, out var organizationError))
        {
            return Results.BadRequest(new { error = organizationError });
        }

        var authenticated = context.User.Identity?.IsAuthenticated == true;
        NaacUser? user = null;
        Guid userId;
        var createIdentity = false;
        NormalizedIdentity? identityData = null;

        if (authenticated)
        {
            if (request.Email is not null
                || request.DisplayName is not null
                || request.Password is not null)
            {
                return Results.BadRequest(new
                {
                    error = "Con una sesión activa, envía email, displayName y password como null."
                });
            }

            user = await userManager.GetUserAsync(context.User);
            if (user is null || user.Status != NaacUserStatus.Active)
            {
                return Results.Unauthorized();
            }

            userId = user.Id;
        }
        else
        {
            if (!TryNormalizeAnonymousIdentity(
                    request,
                    normalizer,
                    out identityData,
                    out var identityValidationError))
            {
                return Results.BadRequest(new { error = identityValidationError });
            }
            if (string.IsNullOrEmpty(request.Password))
            {
                return GenericIdentityFailure();
            }

            var identityProbe = await db.Users
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate => candidate.NormalizedEmail == identityData!.NormalizedEmail,
                    cancellationToken);
            if (identityProbe is null)
            {
                userId = Guid.NewGuid();
                createIdentity = true;
            }
            else
            {
                if (identityProbe.Status != NaacUserStatus.Active)
                {
                    return GenericIdentityFailure();
                }

                user = await userManager.FindByIdAsync(identityProbe.Id.ToString());
                if (user is null || user.Status != NaacUserStatus.Active)
                {
                    return GenericIdentityFailure();
                }
                if (!user.LockoutEnabled)
                {
                    var lockoutResult = await userManager.SetLockoutEnabledAsync(user, true);
                    if (!lockoutResult.Succeeded)
                    {
                        return GenericIdentityFailure();
                    }
                }

                var passwordResult = await signInManager.CheckPasswordSignInAsync(
                    user,
                    request.Password,
                    lockoutOnFailure: true);
                if (!passwordResult.Succeeded)
                {
                    return GenericIdentityFailure();
                }

                userId = user.Id;
            }
        }

        var organizationId = Guid.NewGuid();
        tenantContext.SetUser(userId);
        tenantContext.SetOrganizationForRegistrationCreation(organizationId);

        await using var transaction = await BeginSerializableTransactionAsync(
            db,
            cancellationToken);

        if (!authenticated)
        {
            var transactionalUser = await db.Users.SingleOrDefaultAsync(
                candidate => candidate.NormalizedEmail == identityData!.NormalizedEmail,
                cancellationToken);
            if (createIdentity)
            {
                if (transactionalUser is not null)
                {
                    return GenericIdentityFailure();
                }
            }
            else if (transactionalUser is null
                || transactionalUser.Id != userId
                || transactionalUser.Status != NaacUserStatus.Active)
            {
                return GenericIdentityFailure();
            }
            else
            {
                user = transactionalUser;
            }
        }
        else
        {
            user = await db.Users.SingleOrDefaultAsync(
                candidate => candidate.Id == userId,
                cancellationToken);
            if (user is null || user.Status != NaacUserStatus.Active)
            {
                return Results.Unauthorized();
            }
        }

        if (await HasPlatformAdminRoleAsync(db, userId, cancellationToken))
        {
            return Results.Conflict(new
            {
                error = "Crea esta organización desde la administración de plataforma."
            });
        }

        if (createIdentity)
        {
            var now = DateTime.UtcNow;
            user = new NaacUser
            {
                Id = userId,
                UserName = identityData!.Email,
                Email = identityData.Email,
                DisplayName = identityData.DisplayName,
                Status = NaacUserStatus.Active,
                EmailConfirmed = false,
                LockoutEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var identityResult = await userManager.CreateAsync(user, request.Password!);
            if (!identityResult.Succeeded)
            {
                return GenericIdentityFailure();
            }
        }

        var createdAtUtc = DateTime.UtcNow;
        var organization = new Organization
        {
            OrganizationId = organizationId,
            LegalName = organizationData!.LegalName,
            CommercialName = organizationData.CommercialName,
            TaxIdentifier = organizationData.TaxIdentifier,
            TimeZoneId = organizationData.TimeZoneId,
            Status = OrganizationStatus.Active,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc
        };
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            OrganizationId = organizationId,
            UserId = userId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = createdAtUtc
        };
        db.Organizations.Add(organization);
        db.OrganizationMemberships.Add(membership);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await roleService.BootstrapOrganizationAdminWithinTransactionAsync(
                organizationId,
                userId,
                userId,
                cancellationToken);
        }
        catch (RbacDomainException)
        {
            return Results.Conflict(new { error = GenericConflictError });
        }

        AddAuditEvents(db, userId, organizationId, createdAtUtc);
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        if (!authenticated)
        {
            await signInManager.SignInAsync(user!, isPersistent: false);
        }

        return Results.Json(
            new OrganizationSelfRegistrationCreatedResponse(
                organizationId,
                organization.LegalName,
                organization.CommercialName,
                organization.TimeZoneId),
            statusCode: StatusCodes.Status201Created);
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
            return Results.Conflict(new { error = GenericConflictError });
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 2601 or 2627 })
        {
            return GenericIdentityFailure();
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 1205 })
        {
            return Results.Conflict(new { error = GenericConflictError });
        }
    }

    private static bool TryNormalizeAnonymousIdentity(
        OrganizationSelfRegistrationRequest request,
        ILookupNormalizer normalizer,
        out NormalizedIdentity? normalized,
        out string? error)
    {
        var email = request.Email?.Trim();
        var normalizedEmail = email is null ? null : normalizer.NormalizeEmail(email);
        var displayName = Clean(request.DisplayName);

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
        if (displayName is null || displayName.Length > 120)
        {
            normalized = null;
            error = "Indica un nombre visible de hasta 120 caracteres.";
            return false;
        }

        normalized = new NormalizedIdentity(email, normalizedEmail!, displayName);
        error = null;
        return true;
    }

    private static bool TryNormalizeOrganization(
        OrganizationSelfRegistrationRequest request,
        out NormalizedOrganization? normalized,
        out string? error)
    {
        var legalName = Clean(request.LegalName);
        var commercialName = Clean(request.CommercialName);
        var taxIdentifier = Clean(request.TaxIdentifier)?.ToUpperInvariant();
        var timeZoneId = Clean(request.TimeZoneId);

        if (legalName is null || legalName.Length > 200)
        {
            normalized = null;
            error = "Indica una razón social de hasta 200 caracteres.";
            return false;
        }
        if (commercialName?.Length > 200)
        {
            normalized = null;
            error = "El nombre comercial admite hasta 200 caracteres.";
            return false;
        }
        if (taxIdentifier?.Length > 32)
        {
            normalized = null;
            error = "La identificación fiscal admite hasta 32 caracteres.";
            return false;
        }
        if (!IsValidIanaTimeZone(timeZoneId))
        {
            normalized = null;
            error = "Indica una zona horaria IANA válida de hasta 64 caracteres.";
            return false;
        }

        normalized = new NormalizedOrganization(
            legalName,
            commercialName,
            taxIdentifier,
            timeZoneId!);
        error = null;
        return true;
    }

    private static bool IsValidIanaTimeZone(string? timeZoneId) =>
        timeZoneId is not null
        && timeZoneId.Length <= 64
        && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone)
        && (timeZone.HasIanaId || timeZoneId == "UTC");

    private static Task<bool> HasPlatformAdminRoleAsync(
        NaacDbContext db,
        Guid userId,
        CancellationToken cancellationToken) =>
        db.UserPlatformRoleTemplateAssignments
            .AsNoTracking()
            .AnyAsync(assignment =>
                assignment.UserId == userId
                && assignment.RoleTemplate.Code == PlatformAdminTemplateCode,
                cancellationToken);

    private static void AddAuditEvents(
        NaacDbContext db,
        Guid userId,
        Guid organizationId,
        DateTime occurredAtUtc)
    {
        var detailsJson = JsonSerializer.Serialize(new { source = "organization-self-registration" });
        db.PlatformAuditEvents.Add(new PlatformAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            ActorUserId = userId,
            ActionCode = "platform.organization.self-registered",
            SubjectType = RegistrationSubjectType,
            SubjectId = organizationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
        db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            OrganizationId = organizationId,
            ActorUserId = userId,
            ActionCode = "organization.self-registered",
            SubjectType = RegistrationSubjectType,
            SubjectId = organizationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
    }

    private static IResult GenericIdentityFailure() =>
        Results.BadRequest(new { error = GenericIdentityError });

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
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

    private sealed record NormalizedIdentity(
        string Email,
        string NormalizedEmail,
        string DisplayName);

    private sealed record NormalizedOrganization(
        string LegalName,
        string? CommercialName,
        string? TaxIdentifier,
        string TimeZoneId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationSelfRegistrationRequest(
    string? Email,
    string? DisplayName,
    string? Password,
    string? LegalName,
    string? CommercialName,
    string? TaxIdentifier,
    string? TimeZoneId);

public sealed record OrganizationSelfRegistrationCreatedResponse(
    Guid OrganizationId,
    string LegalName,
    string? CommercialName,
    string TimeZoneId);

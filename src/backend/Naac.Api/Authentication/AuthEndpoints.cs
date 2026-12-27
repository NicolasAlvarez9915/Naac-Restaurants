using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;

namespace Naac.Api.Authentication;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth");

        auth.MapGet("/initial-setup", async (
            InitialOrganizationSetupService setupService,
            CancellationToken cancellationToken) =>
            Results.Ok(new InitialSetupStatusResponse(
                await setupService.IsRequiredAsync(cancellationToken))));

        auth.MapPost("/initial-setup", async (
            InitialSetupRequest request,
            InitialOrganizationSetupService setupService,
            SignInManager<NaacUser> signInManager,
            CancellationToken cancellationToken) =>
        {
            InitialOrganizationSetupResult result;
            try
            {
                result = await setupService.ProvisionAsync(
                    new InitialOrganizationSetupRequest(
                        request.Email,
                        request.DisplayName,
                        request.Password,
                        request.LegalName,
                        request.CommercialName),
                    cancellationToken);
            }
            catch (InitialOrganizationSetupConflictException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (InitialOrganizationSetupIdentityException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (RbacDomainException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }

            await signInManager.SignInAsync(result.User, isPersistent: false);
            return Results.Ok(new InitialSetupResponse(result.OrganizationId));
        });

        auth.MapGet("/antiforgery", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var requestToken = antiforgery.GetAndStoreTokens(context).RequestToken
                ?? throw new InvalidOperationException("The antiforgery request token could not be issued.");
            return Results.Ok(new AntiforgeryTokenResponse(requestToken));
        });

        auth.MapPost("/login", async (
            LoginRequest request,
            UserManager<NaacUser> userManager,
            SignInManager<NaacUser> signInManager,
            ILoggerFactory loggerFactory) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
            {
                return InvalidCredentials();
            }

            var user = await userManager.FindByEmailAsync(request.Email);
            if (user is null || user.Status != NaacUserStatus.Active)
            {
                return InvalidCredentials();
            }

            if (!user.LockoutEnabled)
            {
                var lockoutResult = await userManager.SetLockoutEnabledAsync(user, true);
                if (!lockoutResult.Succeeded)
                {
                    var logger = loggerFactory.CreateLogger("Naac.Api.Authentication");
                    logger.LogError("Could not enable lockout for a user account.");
                    return Results.Problem("No se pudo completar el inicio de sesión.");
                }
            }

            var result = await signInManager.PasswordSignInAsync(
                user,
                request.Password,
                isPersistent: false,
                lockoutOnFailure: true);

            return result.Succeeded ? Results.NoContent() : InvalidCredentials();
        });

        auth.MapPost("/logout", async (SignInManager<NaacUser> signInManager) =>
            {
                await signInManager.SignOutAsync();
                return Results.NoContent();
            })
            .RequireAuthorization();

        auth.MapGet("/session", async (
                UserManager<NaacUser> userManager,
                HttpContext context) =>
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is null || user.Status != NaacUserStatus.Active)
                {
                    return Results.Unauthorized();
                }

                return Results.Ok(new AuthenticatedSessionResponse(
                    user.Id,
                    user.Email!,
                    user.DisplayName));
            })
            .RequireAuthorization();

        auth.MapGet("/organizations", async (
                NaacDbContext dbContext,
                UserManager<NaacUser> userManager,
                HttpContext context) =>
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is null || user.Status != NaacUserStatus.Active)
                {
                    return Results.Unauthorized();
                }

                var organizations = await dbContext.OrganizationMemberships
                    .AsNoTracking()
                    .Where(membership =>
                        membership.UserId == user.Id
                        && membership.Status == OrganizationMembershipStatus.Active
                        && membership.Organization.Status == OrganizationStatus.Active)
                    .OrderBy(membership => membership.Organization.LegalName)
                    .Select(membership => new OrganizationSummaryResponse(
                        membership.OrganizationId,
                        membership.Organization.LegalName,
                        membership.Organization.CommercialName))
                    .ToListAsync();

                return Results.Ok(organizations);
            })
            .RequireAuthorization();

        auth.MapGet("/organizations/{organizationId:guid}/effective-permissions", async (
                Guid organizationId,
                HttpContext context,
                PermissionResolver permissionResolver) =>
            {
                var grants = await permissionResolver.GetEffectivePermissionsAsync(
                    context.User,
                    organizationId,
                    context.RequestAborted);

                return grants is null
                    ? Results.Forbid()
                    : Results.Ok(grants);
            })
            .RequireAuthorization();

        return endpoints;
    }

    private static IResult InvalidCredentials() =>
        Results.Json(
            new LoginErrorResponse("Correo o contraseña inválidos."),
            statusCode: StatusCodes.Status401Unauthorized);
}

public sealed record LoginRequest(string? Email, string? Password);

public sealed record InitialSetupRequest(
    string? Email,
    string? DisplayName,
    string? Password,
    string? LegalName,
    string? CommercialName);

public sealed record InitialSetupStatusResponse(bool Required);

public sealed record InitialSetupResponse(Guid OrganizationId);

public sealed record AntiforgeryTokenResponse(string RequestToken);

public sealed record AuthenticatedSessionResponse(Guid UserId, string Email, string DisplayName);

public sealed record OrganizationSummaryResponse(
    Guid OrganizationId,
    string LegalName,
    string? CommercialName);

public sealed record LoginErrorResponse(string Message);

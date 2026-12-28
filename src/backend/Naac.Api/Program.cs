using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Naac.Api.Authorization;
using Naac.Api.Authentication;
using Naac.Api.Catalog;
using Naac.Api.Inventory;
using Naac.Api.Kitchen;
using Naac.Api.Orders;
using Naac.Api.Organizations;
using Naac.Api.Platform;
using Naac.Api.Rbac;
using Naac.Api.Tenancy;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var angularOrigin = builder.Configuration["Cors:AngularOrigin"];
if (string.IsNullOrWhiteSpace(angularOrigin))
{
    throw new InvalidOperationException("Configure Cors:AngularOrigin with the trusted Angular origin.");
}

var connectionString = builder.Configuration.GetConnectionString("Naac");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddNaacSqlServer(connectionString);
}

builder.Services.AddScoped<TenantContext>();
builder.Services
    .AddIdentityCore<NaacUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<NaacDbContext>()
    .AddSignInManager();

builder.Services
    .AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddCookie(IdentityConstants.ApplicationScheme, options =>
    {
        options.Cookie.Name = "naac.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = false;
        options.Events.OnValidatePrincipal = async context =>
        {
            var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<NaacUser>>();
            var user = await userManager.GetUserAsync(context.Principal!);
            if (user is null || user.Status != NaacUserStatus.Active)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            }
        };
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

builder.Services.AddScoped<PermissionResolver>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<OrderContextService>();
builder.Services.AddScoped<CashContextService>();
builder.Services.AddScoped<InitialPlatformAdminSetupService>();
builder.Services.AddScoped<KitchenRoutingService>();
builder.Services.AddScoped<KitchenWorkflowService>();
builder.Services.AddScoped<RbacRoleService>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(
        OrganizationSelfRegistrationEndpoints.RateLimitPolicyName,
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 5,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(15)
            }));
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-XSRF-TOKEN";
    options.Cookie.Name = "naac.antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});
builder.Services.AddCors(options =>
{
    options.AddPolicy("Angular", policy =>
        policy.WithOrigins(angularOrigin)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseRouting();
app.UseRateLimiter();
app.UseCors("Angular");
app.UseAuthentication();
app.Use(async (context, next) =>
{
    var method = context.Request.Method;
    var isSafeMethod = HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method)
        || HttpMethods.IsTrace(method);

    if (!isSafeMethod && context.Request.Path.StartsWithSegments("/api"))
    {
        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        if (!await antiforgery.IsRequestValidAsync(context))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = "La solicitud no superó la validación antiforgery." });
            return;
        }
    }

    await next();
});
app.UseMiddleware<TenantContextMiddleware>();
app.UseAuthorization();

app.MapHealthChecks("/healthz");
app.MapAuthEndpoints();
app.MapOrganizationRoleAdminEndpoints();
app.MapOrganizationManagementEndpoints();
app.MapPlatformAdministrationEndpoints();
app.MapPlatformAdminInvitationEndpoints();
app.MapPlatformOrganizationEndpoints();
app.MapOrganizationAdminInvitationEndpoints();
app.MapOrganizationStaffInvitationEndpoints();
app.MapOrganizationSelfRegistrationEndpoints();
app.MapCatalogEndpoints();
app.MapInventoryEndpoints();
app.MapOrderEndpoints();
app.MapTableEndpoints();
app.MapCashEndpoints();
app.MapOrderContextEndpoints();
app.MapKitchenConfigurationEndpoints();
app.MapKitchenWorkflowEndpoints();

app.Run();

public partial class Program { }


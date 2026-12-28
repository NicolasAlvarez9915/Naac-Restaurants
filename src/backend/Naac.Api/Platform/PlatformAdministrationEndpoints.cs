using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;

namespace Naac.Api.Platform;

public static class PlatformAdministrationEndpoints
{
    private const string CitiesManage = "cities.manage";
    private const string PlatformAuditRead = "platform.audit.read";
    private const int MaximumSearchLength = 120;
    private const int MaximumPageSize = 100;

    public static IEndpointRouteBuilder MapPlatformAdministrationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup("/api/platform").RequireAuthorization();
        routes.MapGet("/cities", ListCitiesAsync);
        routes.MapGet("/audit-events", ListAuditEventsAsync);

        var writes = routes.AddEndpointFilter(SaveAtomicallyAsync);
        writes.MapPost("/cities", CreateCityAsync);
        writes.MapPut("/cities/{cityId:guid}", UpdateCityAsync);
        writes.MapPut("/cities/{cityId:guid}/status", ChangeCityStatusAsync);
        return endpoints;
    }

    private static async Task<IResult> ListCitiesAsync(
        string? countryCode,
        string? status,
        string? search,
        ClaimsPrincipal user,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.HasPlatformPermissionAsync(
                user, CitiesManage, cancellationToken))
        {
            return Results.Forbid();
        }

        string? normalizedCountry = null;
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            normalizedCountry = countryCode.Trim();
            if (!IsCountryCode(normalizedCountry))
            {
                return Invalid("El país debe ser un código de dos letras mayúsculas.");
            }
        }

        PlatformCityStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<PlatformCityStatus>(status, ignoreCase: true, out var value)
                || !Enum.IsDefined(value))
            {
                return Invalid("El estado de ciudad no es válido.");
            }

            parsedStatus = value;
        }

        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (normalizedSearch?.Length > MaximumSearchLength)
        {
            return Invalid($"La búsqueda no puede superar {MaximumSearchLength} caracteres.");
        }

        var query = db.PlatformCities.AsNoTracking().AsQueryable();
        if (normalizedCountry is not null)
        {
            query = query.Where(city => city.CountryCode == normalizedCountry);
        }
        if (parsedStatus is not null)
        {
            query = query.Where(city => city.Status == parsedStatus);
        }
        if (normalizedSearch is not null)
        {
            var searchTerm = normalizedSearch.ToUpperInvariant();
            query = query.Where(city =>
                city.Name.ToUpper().Contains(searchTerm)
                || city.DepartmentName.ToUpper().Contains(searchTerm));
        }

        var cities = await query
            .OrderBy(city => city.CountryCode)
            .ThenBy(city => city.DepartmentName)
            .ThenBy(city => city.Name)
            .Select(city => new PlatformCityResponse(
                city.CityId,
                city.CountryCode,
                city.DepartmentName,
                city.Name,
                city.OfficialCode,
                city.Status.ToString(),
                city.CreatedAtUtc,
                city.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(cities);
    }

    private static async Task<IResult> CreateCityAsync(
        PlatformCityRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.HasPlatformPermissionAsync(
                context.User, CitiesManage, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalize(request, out var normalized, out var error))
        {
            return Invalid(error!);
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        if (await HasDuplicateCityAsync(db, normalized!, excludedCityId: null, cancellationToken))
        {
            return CityConflict();
        }

        var now = DateTime.UtcNow;
        var city = new PlatformCity
        {
            CityId = Guid.NewGuid(),
            CountryCode = normalized!.CountryCode,
            DepartmentName = normalized.DepartmentName,
            Name = normalized.Name,
            OfficialCode = normalized.OfficialCode,
            Status = PlatformCityStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.PlatformCities.Add(city);
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            "platform.city.created",
            city.CityId,
            new
            {
                countryCode = city.CountryCode,
                departmentName = city.DepartmentName,
                name = city.Name,
                officialCode = city.OfficialCode,
                status = city.Status.ToString()
            },
            now));

        return Results.Created($"/api/platform/cities/{city.CityId}", ToResponse(city));
    }

    private static async Task<IResult> UpdateCityAsync(
        Guid cityId,
        PlatformCityRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.HasPlatformPermissionAsync(
                context.User, CitiesManage, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalize(request, out var normalized, out var error))
        {
            return Invalid(error!);
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        var city = await db.PlatformCities.SingleOrDefaultAsync(
            item => item.CityId == cityId,
            cancellationToken);
        if (city is null)
        {
            return Results.NotFound();
        }

        if (await HasDuplicateCityAsync(db, normalized!, cityId, cancellationToken))
        {
            return CityConflict();
        }

        var before = CitySnapshot(city);
        city.CountryCode = normalized!.CountryCode;
        city.DepartmentName = normalized.DepartmentName;
        city.Name = normalized.Name;
        city.OfficialCode = normalized.OfficialCode;
        city.UpdatedAtUtc = DateTime.UtcNow;
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            "platform.city.updated",
            city.CityId,
            new { before, after = CitySnapshot(city) },
            city.UpdatedAtUtc));

        return Results.Ok(ToResponse(city));
    }

    private static async Task<IResult> ChangeCityStatusAsync(
        Guid cityId,
        PlatformCityStatusRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.HasPlatformPermissionAsync(
                context.User, CitiesManage, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!Enum.TryParse<PlatformCityStatus>(request.Status, ignoreCase: true, out var status)
            || !Enum.IsDefined(status))
        {
            return Invalid("El estado de ciudad no es válido.");
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        var city = await db.PlatformCities.SingleOrDefaultAsync(
            item => item.CityId == cityId,
            cancellationToken);
        if (city is null)
        {
            return Results.NotFound();
        }

        if (city.Status == status)
        {
            return Results.Ok(ToResponse(city));
        }

        var before = CitySnapshot(city);
        city.Status = status;
        city.UpdatedAtUtc = DateTime.UtcNow;
        db.PlatformAuditEvents.Add(CreateAuditEvent(
            actorUserId.Value,
            "platform.city.status-changed",
            city.CityId,
            new { before, after = CitySnapshot(city) },
            city.UpdatedAtUtc));

        return Results.Ok(ToResponse(city));
    }

    private static async Task<IResult> ListAuditEventsAsync(
        string? actionCode,
        string? subjectType,
        Guid? subjectId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int? page,
        int? pageSize,
        ClaimsPrincipal user,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await permissionResolver.HasPlatformPermissionAsync(
                user, PlatformAuditRead, cancellationToken))
        {
            return Results.Forbid();
        }

        var normalizedActionCode = CleanFilter(actionCode);
        var normalizedSubjectType = CleanFilter(subjectType);
        var pageNumber = page ?? 1;
        var boundedPageSize = pageSize ?? 50;
        if (normalizedActionCode?.Length > 100 || normalizedSubjectType?.Length > 60)
        {
            return Invalid("Uno de los filtros de auditoría supera su longitud permitida.");
        }
        if (pageNumber < 1 || boundedPageSize < 1 || boundedPageSize > MaximumPageSize
            || (long)(pageNumber - 1) * boundedPageSize > int.MaxValue)
        {
            return Invalid($"La página debe ser positiva y el tamaño debe estar entre 1 y {MaximumPageSize}.");
        }
        if (fromUtc is not null && toUtc is not null && fromUtc > toUtc)
        {
            return Invalid("La fecha inicial no puede ser posterior a la fecha final.");
        }

        var query = db.PlatformAuditEvents.AsNoTracking().AsQueryable();
        if (normalizedActionCode is not null)
        {
            query = query.Where(item => item.ActionCode == normalizedActionCode);
        }
        if (normalizedSubjectType is not null)
        {
            query = query.Where(item => item.SubjectType == normalizedSubjectType);
        }
        if (subjectId is not null)
        {
            query = query.Where(item => item.SubjectId == subjectId.Value);
        }
        if (fromUtc is not null)
        {
            var from = fromUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc >= from);
        }
        if (toUtc is not null)
        {
            var to = toUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc <= to);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var events = await query
            .OrderByDescending(item => item.OccurredAtUtc)
            .ThenBy(item => item.AuditEventId)
            .Skip((pageNumber - 1) * boundedPageSize)
            .Take(boundedPageSize)
            .Select(item => new PlatformAuditEventResponse(
                item.AuditEventId,
                item.ActorUserId,
                item.ActionCode,
                item.SubjectType,
                item.SubjectId,
                item.OccurredAtUtc,
                item.DetailsJson))
            .ToListAsync(cancellationToken);

        return Results.Ok(new PlatformAuditPageResponse(pageNumber, boundedPageSize, totalCount, events));
    }

    private static async ValueTask<object?> SaveAtomicallyAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<NaacDbContext>();
        var cancellationToken = context.HttpContext.RequestAborted;
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        try
        {
            var result = await next(context);
            if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
            {
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return result;
        }
        catch (DbUpdateException exception)
            when (exception.GetBaseException() is SqlException { Number: 2601 or 2627 })
        {
            return CityConflict();
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException
            || exception.GetBaseException() is SqlException { Number: 1205 })
        {
            return Results.Conflict(new { error = "Otro cambio coincidió con el tuyo. Inténtalo de nuevo." });
        }
    }

    private static bool TryNormalize(
        PlatformCityRequest request,
        out NormalizedCity? normalized,
        out string? error)
    {
        var countryCode = request.CountryCode?.Trim();
        var departmentName = request.DepartmentName?.Trim();
        var name = request.Name?.Trim();
        var officialCode = string.IsNullOrWhiteSpace(request.OfficialCode)
            ? null
            : request.OfficialCode.Trim();

        if (countryCode is null || !IsCountryCode(countryCode))
        {
            normalized = null;
            error = "El país debe ser un código de dos letras mayúsculas.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(departmentName) || departmentName.Length > 100)
        {
            normalized = null;
            error = "Indica un departamento de hasta 100 caracteres.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
        {
            normalized = null;
            error = "Indica un nombre de ciudad de hasta 120 caracteres.";
            return false;
        }
        if (officialCode?.Length > 12
            || officialCode?.Any(character => character > 0x7f || char.IsControl(character)) == true)
        {
            normalized = null;
            error = "El código oficial debe tener hasta 12 caracteres ASCII imprimibles.";
            return false;
        }

        normalized = new NormalizedCity(countryCode, departmentName, name, officialCode);
        error = null;
        return true;
    }

    private static async Task<bool> HasDuplicateCityAsync(
        NaacDbContext db,
        NormalizedCity city,
        Guid? excludedCityId,
        CancellationToken cancellationToken)
    {
        var cities = db.PlatformCities.Where(item =>
            item.CountryCode == city.CountryCode
            && (!excludedCityId.HasValue || item.CityId != excludedCityId.Value));
        if (await cities.AnyAsync(
                item => item.DepartmentName == city.DepartmentName && item.Name == city.Name,
                cancellationToken))
        {
            return true;
        }

        return city.OfficialCode is not null
            && await cities.AnyAsync(
                item => item.CountryCode == city.CountryCode
                    && item.OfficialCode == city.OfficialCode,
                cancellationToken);
    }

    private static PlatformAuditEvent CreateAuditEvent(
        Guid actorUserId,
        string actionCode,
        Guid cityId,
        object details,
        DateTime occurredAtUtc) => new()
    {
        AuditEventId = Guid.NewGuid(),
        ActorUserId = actorUserId,
        ActionCode = actionCode,
        SubjectType = nameof(PlatformCity),
        SubjectId = cityId,
        OccurredAtUtc = occurredAtUtc,
        DetailsJson = JsonSerializer.Serialize(details)
    };

    private static object CitySnapshot(PlatformCity city) => new
    {
        countryCode = city.CountryCode,
        departmentName = city.DepartmentName,
        name = city.Name,
        officialCode = city.OfficialCode,
        status = city.Status.ToString()
    };

    private static PlatformCityResponse ToResponse(PlatformCity city) => new(
        city.CityId,
        city.CountryCode,
        city.DepartmentName,
        city.Name,
        city.OfficialCode,
        city.Status.ToString(),
        city.CreatedAtUtc,
        city.UpdatedAtUtc);

    private static Guid? GetActorUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? userId
            : null;

    private static bool IsCountryCode(string value) =>
        value.Length == 2 && value.All(character => character is >= 'A' and <= 'Z');

    private static string? CleanFilter(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult Invalid(string message) => Results.BadRequest(new { error = message });

    private static IResult CityConflict() =>
        Results.Conflict(new { error = "Ya existe una ciudad con ese país, departamento, nombre o código oficial." });

    private sealed record NormalizedCity(
        string CountryCode,
        string DepartmentName,
        string Name,
        string? OfficialCode);
}

public sealed record PlatformCityRequest(
    string? CountryCode,
    string? DepartmentName,
    string? Name,
    string? OfficialCode);

public sealed record PlatformCityStatusRequest(string? Status);

public sealed record PlatformCityResponse(
    Guid CityId,
    string CountryCode,
    string DepartmentName,
    string Name,
    string? OfficialCode,
    string Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record PlatformAuditEventResponse(
    Guid AuditEventId,
    Guid? ActorUserId,
    string ActionCode,
    string SubjectType,
    Guid SubjectId,
    DateTime OccurredAtUtc,
    string? DetailsJson);

public sealed record PlatformAuditPageResponse(
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<PlatformAuditEventResponse> Items);

using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Bootstrapper;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

try
{
    return await RunAsync(args);
}
catch (BootstrapperException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (SqlException)
{
    Console.Error.WriteLine(
        "Falló una operación SQL. Verifique la conexión y el estado del esquema; no se imprimieron datos sensibles.");
    return 2;
}
catch (DbUpdateException)
{
    Console.Error.WriteLine(
        "Falló una escritura. La transacción fue revertida; no se imprimieron datos sensibles.");
    return 3;
}
catch (InvalidOperationException)
{
    Console.Error.WriteLine(
        "No se pudo completar el bootstrap. Revise el modo de entrada y la configuración; no se imprimieron datos sensibles.");
    return 4;
}

static async Task<int> RunAsync(string[] args)
{
    var organizationAdminRequest = ParseOrganizationAdminArguments(args);
    var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Naac");
    var target = BootstrapDatabaseTarget.FromConnectionString(connectionString);

    Console.WriteLine($"Servidor: {target.Server}");
    Console.WriteLine($"Base de datos: {target.Database}");
    if (organizationAdminRequest is not null)
    {
        Console.WriteLine($"Usuario indicado: {organizationAdminRequest.Email}");
        Console.WriteLine($"OrganizationId indicada: {organizationAdminRequest.OrganizationId}");
    }

    Console.WriteLine($"Para continuar, escriba exactamente: {target.ConfirmationPhrase}");
    if (!target.IsConfirmed(Console.ReadLine()))
    {
        throw new BootstrapperException("Destino no confirmado. No se realizaron cambios.");
    }

    var services = new ServiceCollection();
    services.AddLogging();
    services.AddNaacSqlServer(connectionString!);
    services.AddScoped<Naac.Persistence.Services.RbacRoleService>();
    services
        .AddIdentityCore<NaacUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        })
        .AddEntityFrameworkStores<NaacDbContext>();

    await using var serviceProvider = services.BuildServiceProvider();
    await using var scope = serviceProvider.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<NaacDbContext>();
    var provisioner = new BootstrapProvisioner(
        dbContext,
        scope.ServiceProvider.GetRequiredService<UserManager<NaacUser>>(),
        scope.ServiceProvider.GetRequiredService<Naac.Persistence.Services.RbacRoleService>(),
        scope.ServiceProvider.GetRequiredService<TenantContext>());

    if (organizationAdminRequest is not null)
    {
        await provisioner.ValidateDatabaseSchemaAsync();
        var preview = await provisioner.PreviewOrganizationAdminBootstrapAsync(
            organizationAdminRequest.Email,
            organizationAdminRequest.OrganizationId);
        Console.WriteLine($"Organización: {preview.OrganizationName} ({preview.OrganizationId})");
        Console.WriteLine($"Usuario activo: {preview.Email}");
        Console.WriteLine($"Destino: {target.Server}/{target.Database}");
        var confirmationPhrase =
            $"BOOTSTRAP {preview.OrganizationId}/{preview.Email} {target.Server}/{target.Database}";
        Console.WriteLine($"Para asignar organization-admin, escriba exactamente: {confirmationPhrase}");
        if (!string.Equals(Console.ReadLine(), confirmationPhrase, StringComparison.Ordinal))
        {
            throw new BootstrapperException("Bootstrap cancelado. No se realizaron cambios.");
        }

        await provisioner.BootstrapOrganizationAdminAsync(
            preview.Email,
            preview.OrganizationId);
        Console.WriteLine(
            $"Bootstrap de organization-admin completado para {preview.Email}; organización: {preview.OrganizationName}.");
        return 0;
    }

    await provisioner.ValidateDatabaseAsync();
    var request = ReadBootstrapRequest();
    await provisioner.ValidateDatabaseAsync();
    var result = await provisioner.ProvisionAsync(request);

    Console.WriteLine(
        $"Bootstrap completado para {result.Email}; organización: {result.OrganizationName}.");
    return 0;
}

static OrganizationAdminBootstrapArguments? ParseOrganizationAdminArguments(string[] args)
{
    if (args.Length == 0)
    {
        return null;
    }

    if (args.Length == 3
        && string.Equals(args[0], "--bootstrap-organization-admin", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(args[1])
        && Guid.TryParse(args[2], out var organizationId))
    {
        return new OrganizationAdminBootstrapArguments(args[1], organizationId);
    }

    throw new BootstrapperException(
        "Uso: Naac.Bootstrapper [--bootstrap-organization-admin <correo> <OrganizationId>].");
}

static BootstrapRequest ReadBootstrapRequest()
{
    var email = ReadRequiredLine("Correo: ");
    var displayName = ReadRequiredLine("Nombre visible: ");
    var legalName = ReadRequiredLine("Nombre legal de la organización: ");
    var commercialName = ReadOptionalLine("Nombre comercial (opcional): ");
    var password = ReadHiddenInput("Contraseña: ");
    var confirmation = ReadHiddenInput("Confirme la contraseña: ");
    if (!string.Equals(password, confirmation, StringComparison.Ordinal))
    {
        throw new BootstrapperException("Las contraseñas no coinciden. No se realizaron cambios.");
    }

    return new BootstrapRequest(email, displayName, legalName, commercialName, password);
}

static string ReadRequiredLine(string prompt)
{
    Console.Write(prompt);
    var value = Console.ReadLine();
    if (value is null)
    {
        throw new BootstrapperException("Entrada cancelada. No se realizaron cambios.");
    }

    return value;
}

static string? ReadOptionalLine(string prompt)
{
    Console.Write(prompt);
    return Console.ReadLine();
}

static string ReadHiddenInput(string prompt)
{
    Console.Write(prompt);
    var password = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return password.ToString();
        }

        if (key.Key == ConsoleKey.Escape)
        {
            Console.WriteLine();
            throw new BootstrapperException("Entrada de contraseña cancelada. No se realizaron cambios.");
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            if (password.Length > 0)
            {
                password.Length--;
            }

            continue;
        }

        if (!char.IsControl(key.KeyChar))
        {
            password.Append(key.KeyChar);
        }
    }
}

sealed record OrganizationAdminBootstrapArguments(string Email, Guid OrganizationId);


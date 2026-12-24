using Microsoft.Data.SqlClient;

namespace Naac.Bootstrapper;

public sealed record BootstrapDatabaseTarget(string Server, string Database)
{
    public string ConfirmationPhrase => $"CONFIRM {Server}/{Database}";

    public bool IsConfirmed(string? response) =>
        string.Equals(response, ConfirmationPhrase, StringComparison.Ordinal);

    public static BootstrapDatabaseTarget FromConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new BootstrapperException(
                "Falta la variable de entorno ConnectionStrings__Naac. No se realizaron cambios.");
        }

        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(builder.DataSource)
                || string.IsNullOrWhiteSpace(builder.InitialCatalog))
            {
                throw new BootstrapperException(
                    "La cadena de conexión debe especificar servidor y base de datos. No se realizaron cambios.");
            }

            return new BootstrapDatabaseTarget(builder.DataSource, builder.InitialCatalog);
        }
        catch (ArgumentException)
        {
            throw new BootstrapperException(
                "ConnectionStrings__Naac no contiene una cadena SQL Server válida. No se realizaron cambios.");
        }
    }
}

using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Naac.Persistence.Tenancy;

/// <summary>
/// Writes both keys on every open, including NULL for missing values, so a pooled connection never
/// depends on what its previous user left behind.
/// </summary>
public sealed class TenantSessionContextInterceptor(TenantContext tenantContext) : DbConnectionInterceptor
{
    private const string SetSessionContextSql =
        """
        EXEC sys.sp_set_session_context @key = N'NaacUserId', @value = @userId;
        EXEC sys.sp_set_session_context @key = N'NaacOrganizationId', @value = @organizationId;
        """;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        try
        {
            using var command = CreateCommand(connection);
            command.ExecuteNonQuery();
        }
        catch
        {
            // EF would otherwise reuse the open connection without a complete context.
            connection.Close();
            throw;
        }
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = CreateCommand(connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch
        {
            await connection.CloseAsync();
            throw;
        }
    }

    private DbCommand CreateCommand(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = SetSessionContextSql;
        AddParameter(command, "@userId", tenantContext.UserId);
        AddParameter(command, "@organizationId", tenantContext.OrganizationId);
        return command;
    }

    private static void AddParameter(DbCommand command, string name, Guid? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.Guid;
        parameter.Value = value is null ? DBNull.Value : value.Value;
        command.Parameters.Add(parameter);
    }
}

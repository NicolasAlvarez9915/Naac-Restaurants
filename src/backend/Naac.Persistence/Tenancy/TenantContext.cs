namespace Naac.Persistence.Tenancy;

/// <summary>
/// Validated identity for the current scope. The connection interceptor copies it to SQL Server's
/// SESSION_CONTEXT whenever a connection opens, so set it before opening a transaction.
/// </summary>
public sealed class TenantContext
{
    public Guid? UserId { get; private set; }
    public Guid? OrganizationId { get; private set; }

    /// <summary>Sets the authenticated user and discards any organization validated for another one.</summary>
    public void SetUser(Guid userId)
    {
        UserId = userId;
        OrganizationId = null;
    }

    /// <summary>
    /// Sets the organization. Call it only after verifying that the user has an active membership
    /// in it; never with an identifier taken directly from the client.
    /// </summary>
    public void SetValidatedOrganization(Guid organizationId)
    {
        if (UserId is null)
        {
            throw new InvalidOperationException("Set the user before selecting an organization.");
        }

        OrganizationId = organizationId;
    }
}

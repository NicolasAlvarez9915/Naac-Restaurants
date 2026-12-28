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
    /// Sets the organization after validating an active membership or active platform-admin access
    /// to an active organization; never with an unvalidated identifier from the client.
    /// </summary>
    public void SetValidatedOrganization(Guid organizationId)
    {
        if (UserId is null)
        {
            throw new InvalidOperationException("Set the user before selecting an organization.");
        }

        OrganizationId = organizationId;
    }

    /// <summary>
    /// Sets the tenant after a high-entropy invitation token was resolved through its opaque hash.
    /// Anonymous invitation acceptance relies on the organization-only SQL RLS predicate.
    /// </summary>
    public void SetValidatedOrganizationFromInvitationToken(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("A resolved organization ID is required.", nameof(organizationId));
        }

        OrganizationId = organizationId;
    }

    /// <summary>
    /// Sets the API-generated tenant while its authenticated owner's rows are created atomically.
    /// </summary>
    public void SetOrganizationForRegistrationCreation(Guid organizationId)
    {
        if (UserId is null)
        {
            throw new InvalidOperationException("Set the user before creating an organization.");
        }
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("A generated organization ID is required.", nameof(organizationId));
        }

        OrganizationId = organizationId;
    }
}

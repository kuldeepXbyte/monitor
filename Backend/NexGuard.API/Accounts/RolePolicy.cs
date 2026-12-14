using NexGuard.Domain;

namespace NexGuard.API.Accounts;

/// <summary>Who may change whom. Used by member role changes, member removal and invitations.</summary>
public static class RolePolicy
{
    /// <summary>
    /// Returns a message if <paramref name="actor"/> may not give <paramref name="newRole"/> to someone currently holding
    /// <paramref name="targetCurrent"/> (pass null for a new member or <paramref name="newRole"/> null for removal); otherwise null.
    /// Administrators manage everyone below Owner; only an Owner can touch or create an Owner.
    /// </summary>
    public static string? Check(OrgRole actor, OrgRole? targetCurrent, OrgRole? newRole)
    {
        if (actor < OrgRole.Administrator) return "Only administrators and owners can manage members.";
        if (targetCurrent == OrgRole.Owner && actor != OrgRole.Owner) return "Only an owner can change or remove an owner.";
        if (newRole == OrgRole.Owner && actor != OrgRole.Owner) return "Only an owner can grant the Owner role.";
        return null;
    }
}

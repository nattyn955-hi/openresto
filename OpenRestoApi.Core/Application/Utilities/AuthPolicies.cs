namespace OpenRestoApi.Core.Application.Utilities;

/// <summary>
/// Named authorization policies. Controllers gate on these constants rather than raw role
/// strings, so the role → capability mapping lives in exactly one place
/// (<c>ServiceCollectionExtensions.AddCustomAuthentication</c>). Introducing a role, or
/// swapping roles for fine-grained permission claims later, is a change to the policy
/// definitions only — no controller sweep.
/// </summary>
public static class AuthPolicies
{
    /// <summary>Any signed-in admin user (Owner, Manager, or Staff).</summary>
    public const string RequireAdmin = "RequireAdmin";

    /// <summary>
    /// Manager-level capabilities — Owner, Manager and the legacy Admin claim. Staff is excluded
    /// from public location/brand/email/native-app settings while keeping the rest of the admin.
    /// </summary>
    public const string RequireManager = "RequireManager";

    /// <summary>Owner-only capabilities — user management, API keys, audit, embed and deletion.</summary>
    public const string RequireOwner = "RequireOwner";
}

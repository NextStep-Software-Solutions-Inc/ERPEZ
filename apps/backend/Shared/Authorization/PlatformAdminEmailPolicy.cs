using System.Security.Claims;
using Microsoft.Extensions.Configuration;

namespace ERPEZ.Shared.Authorization;

/// <summary>
/// Resolves break-glass platform administrators from explicit deployment configuration only.
/// The email must come from a signed token claim and must be marked verified by the identity
/// provider (<c>email_verified = true</c>). Client-supplied headers are never accepted, and a
/// missing or empty configuration grants nothing.
/// </summary>
public static class PlatformAdminEmailPolicy
{
    public const string configurationKey = "PlatformAdmin:Emails";
    public const string environmentVariable = "PLATFORM_ADMIN_EMAILS";
    public const string emailVerifiedClaim = "email_verified";

    public static bool IsConfiguredPlatformAdmin(ClaimsPrincipal? user, IConfiguration? configuration)
    {
        if (user?.Identity?.IsAuthenticated != true || !HasVerifiedEmail(user))
        {
            return false;
        }

        var tokenEmail = user.FindFirstValue(ClaimTypes.Email)
            ?? user.FindFirstValue("email")
            ?? user.FindFirstValue("primary_email_address");

        if (string.IsNullOrWhiteSpace(tokenEmail))
        {
            return false;
        }

        var configuredEmails = configuration?[configurationKey]
            ?? Environment.GetEnvironmentVariable(environmentVariable);

        if (string.IsNullOrWhiteSpace(configuredEmails))
        {
            return false;
        }

        var normalizedEmail = tokenEmail.Trim();

        return configuredEmails
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(email => string.Equals(email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasVerifiedEmail(ClaimsPrincipal user) =>
        bool.TryParse(user.FindFirstValue(emailVerifiedClaim), out var verified) && verified;
}

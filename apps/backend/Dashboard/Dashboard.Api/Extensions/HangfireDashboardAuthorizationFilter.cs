using System.Security.Claims;
using Hangfire.Dashboard;

namespace ERPEZ.Api.Extensions;

/// <summary>
/// WP-0.5 H-1: Enforces authenticated Platform Administrator authorization for the Hangfire Dashboard.
/// Replaces Hangfire's default LocalRequestsOnlyAuthorizationFilter so loopback/proxy traffic
/// can never access /hangfire without valid Platform Administrator identity.
/// </summary>
public sealed class HangfireDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        return IsAuthorizedPlatformAdmin(httpContext?.User);
    }

    public static bool IsAuthorizedPlatformAdmin(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var isSuperAdminClaim = user.FindFirst("is_super_admin")?.Value;
        if (string.Equals(isSuperAdminClaim, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return user.IsInRole("Platform Administrator") ||
               user.IsInRole("PlatformAdmin") ||
               user.IsInRole("SuperAdmin");
    }
}

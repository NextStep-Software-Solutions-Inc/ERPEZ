using System.Threading.RateLimiting;
using ERPEZ.Shared.Common;

namespace ERPEZ.TenantManagement.Api.Extensions;

public static class PublicRateLimitPolicies
{
    public const string publicInquiries = "public-inquiries";
    public const string publicLicenseValidate = "public-license-validate";
    public const string publicAuth = "public-auth";
}

/// <summary>
/// WP-0.5 M-3: Partitioned per-IP rate limiting for anonymous TenantManagement endpoints.
/// Multi-instance production deployments should also enforce edge/reverse-proxy or distributed rate limiting.
/// </summary>
public static class PublicRateLimitingExtensions
{
    public static IServiceCollection AddPublicEndpointRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.Headers["Retry-After"] = "60";
                context.HttpContext.Response.ContentType = "application/json";
                await context.HttpContext.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail("Too many requests. Please wait before trying again."),
                    cancellationToken);
            };

            options.AddPolicy(PublicRateLimitPolicies.publicInquiries, ctx =>
                CreateFixedWindow(ctx, permitLimit: 10, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicLicenseValidate, ctx =>
                CreateFixedWindow(ctx, permitLimit: 20, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicAuth, ctx =>
                CreateFixedWindow(ctx, permitLimit: 20, window: TimeSpan.FromMinutes(1)));
        });

        return services;
    }

    private static RateLimitPartition<string> CreateFixedWindow(
        HttpContext httpContext,
        int permitLimit,
        TimeSpan window)
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = window,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }
}

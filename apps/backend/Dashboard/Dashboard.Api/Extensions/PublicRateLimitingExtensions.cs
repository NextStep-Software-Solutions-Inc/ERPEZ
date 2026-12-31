using System.Threading.RateLimiting;
using ERPEZ.Shared.Common;
using Microsoft.AspNetCore.RateLimiting;

namespace ERPEZ.Api.Extensions;

public static class PublicRateLimitPolicies
{
    public const string publicValidate = "public-validate";
    public const string publicApply = "public-apply";
    public const string publicQuotation = "public-quotation";
    public const string publicRfqPdf = "public-rfq-pdf";
    public const string publicStatus = "public-status";
    public const string publicRead = "public-read";
}

/// <summary>
/// WP-0.5 M-3 & L-1: In-process partitioned rate limiting for anonymous public endpoints
/// (partitioned by server-observed RemoteIpAddress + target project/resource ID where applicable).
/// Note: Multi-instance production deployments should enforce complementary edge/reverse-proxy
/// or distributed rate limiting in front of API replicas.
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

            options.AddPolicy(PublicRateLimitPolicies.publicValidate, ctx =>
                CreateFixedWindow(ctx, includeRouteId: true, permitLimit: 20, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicApply, ctx =>
                CreateFixedWindow(ctx, includeRouteId: true, permitLimit: 10, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicQuotation, ctx =>
                CreateFixedWindow(ctx, includeRouteId: true, permitLimit: 10, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicRfqPdf, ctx =>
                CreateFixedWindow(ctx, includeRouteId: true, permitLimit: 15, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicStatus, ctx =>
                CreateFixedWindow(ctx, includeRouteId: false, permitLimit: 20, window: TimeSpan.FromMinutes(1)));

            options.AddPolicy(PublicRateLimitPolicies.publicRead, ctx =>
                CreateFixedWindow(ctx, includeRouteId: false, permitLimit: 60, window: TimeSpan.FromMinutes(1)));
        });

        return services;
    }

    private static RateLimitPartition<string> CreateFixedWindow(
        HttpContext httpContext,
        bool includeRouteId,
        int permitLimit,
        TimeSpan window)
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var routeId = includeRouteId && httpContext.Request.RouteValues.TryGetValue("id", out var rawId)
            ? rawId?.ToString() ?? "none"
            : "global";
        var partitionKey = $"{ip}:{routeId}";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = window,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }
}

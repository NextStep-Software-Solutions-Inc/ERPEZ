using ERPEZ.Shared.Middlewares;
using Hangfire;

namespace ERPEZ.TenantManagement.Api.Extensions;

public static class MiddlewareExtensions
{
    /// <summary>
    /// Registers the common middleware pipeline for the API.
    /// </summary>
    public static WebApplication UseApiMiddlewares(this WebApplication app)
    {
        // 0. Forwarded Headers FIRST (process trusted proxy headers)
        app.UseForwardedHeaders();

        // 1. Exception handling FIRST (catches errors from all middleware)
        app.UseExceptionHandler();

        // 2. CORS (MUST be executed before HttpsRedirection so CORS preflight requests receive headers)
        app.UseCors(app.Environment.EnvironmentName.ToLower());

        // 3. HTTPS redirection (disabled in Development to avoid 307 preflight CORS stalls)
        if (!app.Environment.IsDevelopment())
        {
            app.UseHttpsRedirection();
        }

        // 4. Swagger (development only)
        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(options =>
            {
                options.EnablePersistAuthorization();
                options.DisplayRequestDuration();
                options.DocExpansion(Swashbuckle.AspNetCore.SwaggerUI.DocExpansion.None);
                options.DefaultModelsExpandDepth(-1);
                options.EnableDeepLinking();
            });
        }

        // 5. Routing
        app.UseRouting();

        // 6. Authentication (after routing)
        app.UseAuthentication();

        // 6.1 Tenant Resolution (extracts candidate tenant from JWT or header if provided)
        app.UseMiddleware<TenantResolutionMiddleware>();

        // 7. Authorization (after authentication)
        app.UseAuthorization();

        // 7.1 Public endpoint rate limiting (WP-0.5 M-3)
        app.UseRateLimiter();

        // 8. Response caching/compression (after auth, before endpoints)
        app.UseResponseCaching();
        app.UseResponseCompression();

        // 9. Hangfire Dashboard endpoint (WP-0.5 H-1: disabled by default outside Development;
        //    requires authenticated Platform Administrator authorization whenever enabled)
        var enableHangfireDashboard = app.Configuration.GetValue(
            "Hangfire:EnableDashboard",
            app.Environment.IsDevelopment());
        if (enableHangfireDashboard)
        {
            app.UseHangfireDashboard("/hangfire", new DashboardOptions
            {
                Authorization = [new HangfireDashboardAuthorizationFilter()]
            });
        }

        return app;
    }
}

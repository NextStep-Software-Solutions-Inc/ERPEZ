using System.Text;
using ERPEZ.Shared.Common;
using ERPEZ.TenantManagement.Api.Configuration;
using ERPEZ.TenantManagement.Application.Common.Interfaces;
using ERPEZ.TenantManagement.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERPEZ.TenantManagement.Api.Controllers;

[Route("api/webhooks/clerk")]
[Route("webhooks/clerk")]
[ApiController]
public class ClerkWebhookController(
    IWebhookInboxService inboxService,
    IOptions<ClerkSettings> clerkSettings,
    IConfiguration configuration,
    IServiceProvider serviceProvider,
    ILogger<ClerkWebhookController> logger,
    IWebHostEnvironment? environment = null) : ControllerBase
{
    private readonly ClerkSettings settings = clerkSettings.Value;

    /// <summary>
    /// Ingests and processes Clerk organization and membership lifecycle webhooks into the durable inbox.
    /// WP-0.5 H-2: Fails closed outside Development if Clerk:WebhookSecret is missing or placeholder.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    public async Task<IActionResult> HandleWebhook(CancellationToken cancellationToken)
    {
        string payload;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
        {
            payload = await reader.ReadToEndAsync(cancellationToken);
        }

        var secret = string.IsNullOrWhiteSpace(settings.WebhookSecret)
            ? configuration["Clerk:WebhookSecret"]
            : settings.WebhookSecret;
        var svixId = Request.Headers["svix-id"].FirstOrDefault();
        var svixTimestamp = Request.Headers["svix-timestamp"].FirstOrDefault();
        var svixSignature = Request.Headers["svix-signature"].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(svixId))
        {
            return BadRequest(ApiResponse<object>.Fail("Missing required 'svix-id' header."));
        }

        var hasValidSecret = !string.IsNullOrWhiteSpace(secret) &&
                             !secret.Contains("placeholder", StringComparison.OrdinalIgnoreCase);

        if (!hasValidSecret)
        {
            // WP-0.5 H-2: Fail closed in non-Development environments (and when environment is unknown).
            if (environment == null || !environment.IsDevelopment())
            {
                logger.LogError("Clerk webhook rejected for svix-id {SvixId}: Clerk:WebhookSecret is missing or placeholder.", svixId);
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    ApiResponse<object>.Fail("Webhook signature verification is not configured."));
            }

            logger.LogWarning("Development-only unsigned Clerk webhook accepted for svix-id {SvixId} because Clerk:WebhookSecret is unconfigured.", svixId);
        }
        else
        {
            if (!SvixWebhookVerifier.VerifySignature(payload, svixId, svixTimestamp ?? string.Empty, svixSignature ?? string.Empty, secret!))
            {
                logger.LogWarning("Invalid Clerk webhook signature received for svix-id {SvixId}.", svixId);
                return Unauthorized(ApiResponse<object>.Fail("Invalid webhook signature."));
            }
        }

        // Transactionally ingest into durable WebhookInbox
        var status = await inboxService.IngestAsync(svixId, payload, cancellationToken);
        if (status == WebhookIngestionStatus.Duplicate)
        {
            return Ok(ApiResponse<object>.Success("Webhook already processed."));
        }

        // Best-effort immediate background execution
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = serviceProvider.CreateScope();
                var scopedInbox = scope.ServiceProvider.GetRequiredService<IWebhookInboxService>();
                await scopedInbox.ProcessPendingBatchAsync(10, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background processing of webhook batch failed");
            }
        });

        return Accepted(ApiResponse<object>.Success("Webhook accepted for processing."));
    }
}

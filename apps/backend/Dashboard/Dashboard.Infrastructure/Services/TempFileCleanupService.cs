using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERPEZ.Infrastructure.Services;

public class TempFileCleanupService(
    IServiceProvider serviceProvider,
    IOptions<FileRegistryOptions> fileRegistryOptions,
    ILogger<TempFileCleanupService> logger) : BackgroundService
{
    private readonly TimeSpan checkInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Temp File Cleanup Service started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!fileRegistryOptions.Value.EnforceRegistry)
                {
                    logger.LogDebug("Skipping temp file cleanup while FileRegistry:EnforceRegistry is false (pre-WP-0.3C activation boundary).");
                }
                else
                {
                    using var scope = serviceProvider.CreateScope();
                    var registryService = scope.ServiceProvider.GetRequiredService<IFileRegistryService>();

                    var cleanupResult = await registryService.CleanupExpiredTempFilesAsync(stoppingToken);
                    var recoveryResult = await registryService.RecoverIncompletePromotionsAsync(stoppingToken);

                    if (cleanupResult.DeletedCount > 0 || cleanupResult.FailedCount > 0 ||
                        recoveryResult.FinalizedCount > 0 || recoveryResult.CompensatedCount > 0 || recoveryResult.FailedCount > 0)
                    {
                        logger.LogInformation(
                            "Temp cleanup & promotion recovery: TempDeleted={TempDeleted}, TempFailed={TempFailed}, RecoveryFinalized={RecoveryFinalized}, RecoveryCompensated={RecoveryCompensated}, RecoveryFailed={RecoveryFailed}",
                            cleanupResult.DeletedCount,
                            cleanupResult.FailedCount,
                            recoveryResult.FinalizedCount,
                            recoveryResult.CompensatedCount,
                            recoveryResult.FailedCount);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error occurred while cleaning up expired temp files or recovering incomplete promotions.");
            }

            await Task.Delay(checkInterval, stoppingToken);
        }

        logger.LogInformation("Temp File Cleanup Service stopped.");
    }
}

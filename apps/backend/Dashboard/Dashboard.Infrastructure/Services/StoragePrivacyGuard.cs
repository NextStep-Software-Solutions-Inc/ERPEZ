using System.Collections.Concurrent;
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Runtime & startup container privacy guard (WP-0.3A.1 H3).
/// When FileRegistry:EnforceRegistry is false, does not touch storage (safe for code-only tests).
/// When FileRegistry:EnforceRegistry is true, verifies both temp and permanent containers are
/// PublicAccessType.None; caches verified-private state briefly, NEVER caches failure, and fails closed.
/// </summary>
public sealed class StoragePrivacyGuard(
    IServiceProvider serviceProvider,
    IOptions<FileRegistryOptions> options,
    ILogger<StoragePrivacyGuard> logger) : IStoragePrivacyGuard
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private DateTimeOffset? verifiedPrivateUntilUtc;
    private static readonly TimeSpan verificationCacheTtl = TimeSpan.FromMinutes(5);

    public async Task<bool> EnsureContainersPrivateAsync(CancellationToken cancellationToken = default)
    {
        if (!options.Value.EnforceRegistry)
        {
            return true;
        }

        if (verifiedPrivateUntilUtc.HasValue && DateTimeOffset.UtcNow < verifiedPrivateUntilUtc.Value)
        {
            return true;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (verifiedPrivateUntilUtc.HasValue && DateTimeOffset.UtcNow < verifiedPrivateUntilUtc.Value)
            {
                return true;
            }

            using var scope = serviceProvider.CreateScope();
            var storageService = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
            var isPrivate = await storageService.VerifyContainersPrivateAsync(cancellationToken);
            if (!isPrivate)
            {
                verifiedPrivateUntilUtc = null;
                logger.LogCritical("Storage privacy verification FAILED: one or more blob containers are publicly accessible. Blocking protected file operations.");
                return false;
            }

            verifiedPrivateUntilUtc = DateTimeOffset.UtcNow.Add(verificationCacheTtl);
            return true;
        }
        catch (Exception ex)
        {
            verifiedPrivateUntilUtc = null;
            logger.LogCritical(ex, "Storage privacy verification threw an error; failing closed for protected file operations.");
            return false;
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>
/// Startup hosted service invoking IStoragePrivacyGuard when FileRegistry:EnforceRegistry is enabled.
/// </summary>
public sealed class StoragePrivacyStartupHostedService(
    IStoragePrivacyGuard privacyGuard,
    IOptions<FileRegistryOptions> options,
    ILogger<StoragePrivacyStartupHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.EnforceRegistry)
        {
            logger.LogInformation("FileRegistry:EnforceRegistry is false; skipping startup blob container privacy probe.");
            return;
        }

        var ok = await privacyGuard.EnsureContainersPrivateAsync(cancellationToken);
        if (!ok)
        {
            logger.LogCritical("Startup container privacy check FAILED. Protected file endpoints will fail closed until container privacy is restored.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Configurable per-IP and per-project sliding-window rate limiter for anonymous POST /files/public/upload (WP-0.3A.1 M2).
/// Uses server-observed RemoteIpAddress rather than trusting arbitrary client-supplied forwarded headers.
/// </summary>
public sealed class PublicUploadRateLimiter(IOptions<FileRegistryOptions> options) : IPublicUploadRateLimiter
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> ipWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> projectWindows = new();
    private static readonly TimeSpan window = TimeSpan.FromMinutes(1);

    public (bool Allowed, int RetryAfterSeconds, string? Reason) TryAcquire(string clientIp, Guid projectId)
    {
        var now = DateTimeOffset.UtcNow;
        var maxPerIp = Math.Max(1, options.Value.PublicUploadMaxPerIpPerMinute);
        var maxPerProject = Math.Max(1, options.Value.PublicUploadMaxPerProjectPerMinute);
        var normalizedIp = string.IsNullOrWhiteSpace(clientIp) ? "unknown" : clientIp.Trim();

        var ipQueue = ipWindows.GetOrAdd(normalizedIp, _ => new Queue<DateTimeOffset>());
        lock (ipQueue)
        {
            Prune(ipQueue, now);
            if (ipQueue.Count >= maxPerIp)
            {
                var retry = ComputeRetryAfter(ipQueue.Peek(), now);
                return (false, retry, "Upload rate limit exceeded for this IP address. Please wait before uploading more files.");
            }

            if (projectId != Guid.Empty)
            {
                var projQueue = projectWindows.GetOrAdd(projectId, _ => new Queue<DateTimeOffset>());
                lock (projQueue)
                {
                    Prune(projQueue, now);
                    if (projQueue.Count >= maxPerProject)
                    {
                        var retry = ComputeRetryAfter(projQueue.Peek(), now);
                        return (false, retry, "Upload rate limit exceeded for this procurement project. Please try again shortly.");
                    }
                    projQueue.Enqueue(now);
                }
            }

            ipQueue.Enqueue(now);
            return (true, 0, null);
        }
    }

    private static void Prune(Queue<DateTimeOffset> queue, DateTimeOffset now)
    {
        var cutoff = now - window;
        while (queue.Count > 0 && queue.Peek() <= cutoff)
        {
            queue.Dequeue();
        }
    }

    private static int ComputeRetryAfter(DateTimeOffset oldest, DateTimeOffset now)
    {
        var remaining = (oldest + window) - now;
        return Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
    }
}

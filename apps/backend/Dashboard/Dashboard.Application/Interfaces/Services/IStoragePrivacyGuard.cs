namespace ERPEZ.Application.Interfaces.Services;

/// <summary>
/// Enforces that Azure Blob Storage containers (temp, permanent) remain private (PublicAccessType.None)
/// whenever FileRegistry:EnforceRegistry is enabled. Fails closed if privacy cannot be verified.
/// </summary>
public interface IStoragePrivacyGuard
{
    Task<bool> EnsureContainersPrivateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Configurable per-IP and per-project rate limiter for anonymous public file uploads.
/// </summary>
public interface IPublicUploadRateLimiter
{
    (bool Allowed, int RetryAfterSeconds, string? Reason) TryAcquire(string clientIp, Guid projectId);
}

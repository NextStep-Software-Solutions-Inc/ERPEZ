namespace ERPEZ.Application.Options;

/// <summary>
/// Safe activation boundary and security controls for WP-0.3 centralized file registry enforcement.
/// Defaults to EnforceRegistry = false during WP-0.3A (before WP-0.3B migration and WP-0.3C backfill exist).
/// When false, generic file endpoints fail closed (503) rather than exposing legacy IDOR behavior,
/// while authorized generated-document workflows remain functional.
/// </summary>
public sealed class FileRegistryOptions
{
    public const string sectionName = "FileRegistry";

    /// <summary>
    /// Must remain false until storage."StoredFileMetadata" is migrated (WP-0.3B) and backfilled (WP-0.3C).
    /// </summary>
    public bool EnforceRegistry { get; set; }

    /// <summary>
    /// Lifetime of temporary uploads (authenticated and public) before cleanup eligibility.
    /// </summary>
    public int TempUploadExpiryMinutes { get; set; } = 30;

    /// <summary>
    /// Threshold after which a PendingPromotion record is considered incomplete and eligible for recovery.
    /// </summary>
    public int StalePromotionRecoveryMinutes { get; set; } = 5;

    /// <summary>
    /// Per-IP sliding-window upload limit for anonymous POST /files/public/upload.
    /// </summary>
    public int PublicUploadMaxPerIpPerMinute { get; set; } = 20;

    /// <summary>
    /// Per-project sliding-window upload limit for anonymous POST /files/public/upload.
    /// </summary>
    public int PublicUploadMaxPerProjectPerMinute { get; set; } = 60;

    /// <summary>
    /// Explicit HTTPS host allowlist for external bid-notice document redirects.
    /// Empty by default (all arbitrary external redirects are blocked).
    /// </summary>
    public List<string> AllowedExternalRedirectHosts { get; set; } = [];
}

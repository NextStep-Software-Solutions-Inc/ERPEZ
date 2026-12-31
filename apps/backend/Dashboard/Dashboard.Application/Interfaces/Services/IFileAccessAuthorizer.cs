namespace ERPEZ.Application.Interfaces.Services;

/// <summary>
/// Unified file access authorization facade (WP-0.4).
/// Backed by the single centralized FileAccessPolicyService so there are no competing authorization paths.
/// </summary>
public interface IFileAccessAuthorizer : IFileAccessPolicyService
{
}

public sealed record FileAccessAuditEvent(
    DateTime TimestampUtc,
    Guid FileId,
    FileAccessOperation Operation,
    bool Allowed,
    int HttpStatusCode,
    string Reason,
    Guid? TenantId,
    string? ActorSub,
    string? OwnerResourceType,
    Guid? OwnerResourceId);

/// <summary>
/// Structured audit sink recording every authorized and denied file access decision (WP-0.4).
/// </summary>
public interface IFileAccessAuditSink
{
    void Record(FileAccessAuditEvent auditEvent);
}

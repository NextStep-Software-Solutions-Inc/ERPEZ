using ERPEZ.Application.Interfaces.Services;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Infrastructure.Services;

/// <summary>
/// Default structured audit logger for all authorized and denied file access attempts (WP-0.4).
/// </summary>
public sealed class StructuredFileAccessAuditSink(ILogger<StructuredFileAccessAuditSink> logger) : IFileAccessAuditSink
{
    public void Record(FileAccessAuditEvent auditEvent)
    {
        if (auditEvent.Allowed)
        {
            logger.LogInformation(
                "FILE_ACCESS_AUDIT outcome=ALLOWED fileId={FileId} operation={Operation} httpStatus={HttpStatus} tenantId={TenantId} actorSub={ActorSub} resourceType={ResourceType} resourceId={ResourceId} timestampUtc={TimestampUtc:O} reason={Reason}",
                auditEvent.FileId,
                auditEvent.Operation,
                auditEvent.HttpStatusCode,
                auditEvent.TenantId,
                auditEvent.ActorSub ?? "anonymous",
                auditEvent.OwnerResourceType ?? "unknown",
                auditEvent.OwnerResourceId,
                auditEvent.TimestampUtc,
                auditEvent.Reason);
        }
        else
        {
            logger.LogWarning(
                "FILE_ACCESS_AUDIT outcome=DENIED fileId={FileId} operation={Operation} httpStatus={HttpStatus} tenantId={TenantId} actorSub={ActorSub} resourceType={ResourceType} resourceId={ResourceId} timestampUtc={TimestampUtc:O} reason={Reason}",
                auditEvent.FileId,
                auditEvent.Operation,
                auditEvent.HttpStatusCode,
                auditEvent.TenantId,
                auditEvent.ActorSub ?? "anonymous",
                auditEvent.OwnerResourceType ?? "unknown",
                auditEvent.OwnerResourceId,
                auditEvent.TimestampUtc,
                auditEvent.Reason);
        }
    }
}

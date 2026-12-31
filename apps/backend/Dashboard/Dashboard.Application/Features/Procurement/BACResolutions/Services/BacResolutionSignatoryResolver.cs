using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Common.Helpers;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Exceptions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ERPEZ.Application.Features.Procurement.BACResolutions.Services;

public sealed class BacResolutionSignatoryResolver(
    IUnitOfWork unitOfWork,
    IConfiguration configuration,
    ILogger<BacResolutionSignatoryResolver> logger) : IBacResolutionSignatoryResolver
{
    private static readonly JsonSerializerOptions snapshotJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static readonly HashSet<BACAppointmentRole> standingResolutionRoles =
    [
        BACAppointmentRole.Chairperson,
        BACAppointmentRole.ViceChairperson,
        BACAppointmentRole.RegularMember
    ];

    public async Task ValidateCommitteeSelectionAsync(
        Guid tenantId,
        Guid committeeId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            throw new ForbiddenException("Active tenant context is required.");

        var committee = await unitOfWork.BACCommitteeRepository.GetByIdAsync(committeeId, cancellationToken);
        if (committee == null || committee.IsDeleted || committee.TenantId != tenantId)
            throw new NotFoundException($"BAC Committee '{committeeId}' was not found in the active tenant.");

        if (!committee.IsActive)
            throw new ValidationException($"BAC Committee '{committee.Code}' is inactive and cannot be assigned.");

        if (committee.CommitteeType != BACCommitteeType.BAC)
            throw new ValidationException($"Committee '{committee.Code}' is of type '{committee.CommitteeType}'; only 'BAC' committees can be assigned to a procurement project or BAC resolution.");
    }

    public async Task FreezeCommitteeOnSubmissionAsync(
        ProcurementProject project,
        BACResolution resolution,
        CancellationToken cancellationToken = default)
    {
        if (resolution.IsSignatoriesLocked)
            return;

        var resolved = await ResolveAsync(project, resolution, null, null, cancellationToken);
        if (!resolved.IsValidForFinalization)
            throw new ConflictException(string.Join(" ", resolved.BlockingErrors));

        if (resolved.Snapshot.CommitteeId.HasValue && !resolution.BACCommitteeId.HasValue)
        {
            resolution.BACCommitteeId = resolved.Snapshot.CommitteeId.Value;
        }
    }

    public async Task<BacResolutionSignatorySnapshot> FinalizeAndLockSignatoriesAsync(
        ProcurementProject project,
        BACResolution resolution,
        Guid? officeId,
        string actor,
        string? explicitApproverName = null,
        CancellationToken cancellationToken = default)
    {
        // Idempotent: once locked, never overwrite or re-query live tables.
        if (resolution.IsSignatoriesLocked)
        {
            var existing = DeserializeSnapshot(resolution.SignatoriesSnapshotJson!);
            if (existing != null)
                return existing;
        }

        var resolved = await ResolveAsync(project, resolution, officeId, explicitApproverName, cancellationToken);
        if (!resolved.IsValidForFinalization)
            throw new ConflictException(string.Join(" ", resolved.BlockingErrors));

        var lockedAtUtc = DateTime.UtcNow;
        var snapshot = resolved.Snapshot;
        snapshot.LockedAtUtc = lockedAtUtc;
        snapshot.LockedBy = actor;

        if (snapshot.CommitteeId.HasValue)
            resolution.BACCommitteeId = snapshot.CommitteeId.Value;

        resolution.SignatoriesSnapshotJson = JsonSerializer.Serialize(snapshot, snapshotJsonOptions);
        resolution.SignatoriesLockedAtUtc = lockedAtUtc;
        resolution.SignatoriesLockedBy = actor;

        return snapshot;
    }

    public async Task<ResolvedBacResolutionSignatories> ResolveAsync(
        ProcurementProject project,
        BACResolution resolution,
        Guid? officeId = null,
        string? explicitApproverName = null,
        CancellationToken cancellationToken = default)
    {
        // 1. Immutable locked snapshot always wins without querying live tables.
        if (resolution.IsSignatoriesLocked)
        {
            var lockedSnapshot = DeserializeSnapshot(resolution.SignatoriesSnapshotJson!);
            if (lockedSnapshot != null)
            {
                lockedSnapshot.SourceMode = BacResolutionSignatorySourceMode.Snapshot;
                return new ResolvedBacResolutionSignatories
                {
                    Snapshot = lockedSnapshot
                };
            }
        }

        var warnings = new List<string>();
        var blockingErrors = new List<string>();
        var tenantId = resolution.TenantId != Guid.Empty ? resolution.TenantId : project.TenantId;
        var asOfDate = resolution.DateResolved != default
            ? DateOnly.FromDateTime(resolution.DateResolved)
            : DateOnly.FromDateTime(DateTime.UtcNow);

        // Hydrate explicit project-specific representatives (distinct from standing BAC members; never inferred or fabricated).
        var endUserRep = project.EndUserRepresentativeId.HasValue
            ? await unitOfWork.UserRepository.GetByIdAsync(project.EndUserRepresentativeId.Value, cancellationToken)
            : null;
        var techRep = project.TechRepresentativeId.HasValue
            ? await unitOfWork.UserRepository.GetByIdAsync(project.TechRepresentativeId.Value, cancellationToken)
            : null;

        var endUserRepName = endUserRep?.FullName?.Trim()
            ?? project.EndUserRepresentative?.FullName?.Trim()
            ?? string.Empty;
        var endUserRepPosition = !string.IsNullOrWhiteSpace(endUserRepName)
            ? "Provisional Member, End-user Rep"
            : string.Empty;
        var techRepName = techRep?.FullName?.Trim()
            ?? project.TechRepresentative?.FullName?.Trim()
            ?? string.Empty;
        var techRepPosition = !string.IsNullOrWhiteSpace(techRepName)
            ? "Provisional Member, Tech Rep"
            : string.Empty;

        // Hydrate HoPE separately via existing approval/workflow authority (never from BACAppointment).
        var (headOfAgencyName, headOfAgencyTitle) = await ResolveHopeAsync(
            project, officeId, explicitApproverName, cancellationToken);

        // 2. Per-tenant BAC onboarding detection: ONLY CommitteeType == BAC counts.
        // TWG-only or Secretariat-only tenants are NOT classified as onboarded for BAC Resolution signatories.
        var allTenantCommittees = unitOfWork.BACCommitteeRepository != null
            ? await unitOfWork.BACCommitteeRepository.GetAllWithAppointmentsAsync(activeOnly: false, cancellationToken)
            : [];

        var bacCommittees = allTenantCommittees
            .Where(c => !c.IsDeleted
                        && (tenantId == Guid.Empty || c.TenantId == tenantId)
                        && c.CommitteeType == BACCommitteeType.BAC)
            .ToList();

        // 3. Legacy-Only tenant path (0 BAC committees in this tenant).
        if (bacCommittees.Count == 0)
        {
            if (resolution.BACCommitteeId.HasValue || project.BACCommitteeId.HasValue)
            {
                blockingErrors.Add("Assigned BAC committee was not found in the active tenant.");
                return new ResolvedBacResolutionSignatories
                {
                    Snapshot = BuildEmptySnapshot(BacResolutionSignatorySourceMode.Appointments, null, null, null, asOfDate, endUserRepName, endUserRepPosition, techRepName, techRepPosition, headOfAgencyName, headOfAgencyTitle),
                    Warnings = warnings,
                    BlockingErrors = blockingErrors
                };
            }

            logger.LogWarning(
                "BAC_RESOLUTION_SIGNATORY_LEGACY_FALLBACK tenantId={TenantId} resolutionId={ResolutionId} resolutionNo={ResolutionNumber} reason=NoBacCommitteesConfigured",
                tenantId, resolution.Id, resolution.ResolutionNumber);

            var legacyMembers = await DocumentSignatoryResolver.ResolveActiveBacMembersAsync(unitOfWork, cancellationToken);
            var mappedLegacy = legacyMembers
                .OrderBy(m => m.Order)
                .Select((m, idx) => new BacResolutionSignatoryEntry
                {
                    AppointmentId = null,
                    FullName = m.FullName,
                    Position = m.Position,
                    RoleLabel = !string.IsNullOrWhiteSpace(m.Role) ? m.Role : m.Position,
                    AppointmentRole = m.Role,
                    Order = m.Order > 0 ? m.Order : idx + 1
                })
                .ToList();

            return new ResolvedBacResolutionSignatories
            {
                Snapshot = new BacResolutionSignatorySnapshot
                {
                    SchemaVersion = 1,
                    SourceMode = BacResolutionSignatorySourceMode.LegacyFallback,
                    ResolvedAsOfDate = asOfDate,
                    EndUserRepName = endUserRepName,
                    EndUserRepPosition = endUserRepPosition,
                    TechRepName = techRepName,
                    TechRepPosition = techRepPosition,
                    BacMembers = mappedLegacy,
                    HeadOfAgencyName = headOfAgencyName,
                    HeadOfAgencyTitle = headOfAgencyTitle
                },
                Warnings = warnings,
                BlockingErrors = blockingErrors
            };
        }

        // 4. Onboarded tenant path — NEVER fall back silently to legacy BACMembers.
        var effectiveCommitteeId = resolution.BACCommitteeId ?? project.BACCommitteeId;
        BACCommittee? targetCommittee = null;

        if (effectiveCommitteeId.HasValue)
        {
            targetCommittee = bacCommittees.FirstOrDefault(c => c.Id == effectiveCommitteeId.Value);
            if (targetCommittee == null)
            {
                blockingErrors.Add($"Assigned BAC committee '{effectiveCommitteeId.Value}' was not found or is not a BAC committee in the active tenant.");
            }
        }
        else if (bacCommittees.Count == 1)
        {
            // Safe historical auto-resolution ONLY when the tenant has exactly 1 BAC committee total (active or inactive).
            targetCommittee = bacCommittees[0];
        }
        else
        {
            blockingErrors.Add(
                $"Multiple BAC committees ({bacCommittees.Count}) exist for this tenant. Explicitly select the responsible BAC committee before submitting or approving this resolution.");
        }

        if (targetCommittee == null)
        {
            return new ResolvedBacResolutionSignatories
            {
                Snapshot = BuildEmptySnapshot(BacResolutionSignatorySourceMode.Appointments, effectiveCommitteeId, null, null, asOfDate, endUserRepName, endUserRepPosition, techRepName, techRepPosition, headOfAgencyName, headOfAgencyTitle),
                Warnings = warnings,
                BlockingErrors = blockingErrors
            };
        }

        // 5. Load appointments for the target committee and evaluate historical validity as of DateResolved.
        var committeeAppointments = await unitOfWork.BACAppointmentRepository.GetByCommitteeIdAsync(
            targetCommittee.Id, cancellationToken);

        var standingCandidates = committeeAppointments
            .Where(a => !a.IsDeleted
                        && (tenantId == Guid.Empty || a.TenantId == tenantId)
                        && standingResolutionRoles.Contains(a.AppointmentRole))
            .ToList();

        // Safeguard A: Detect same-day supersession ambiguity and fail safely rather than arbitrarily choosing.
        foreach (var superseded in standingCandidates.Where(a => a.WasSupersededOnExactDate(asOfDate)))
        {
            var hasReplacementOnSameDate = standingCandidates.Any(r =>
                r.SupersedesAppointmentId == superseded.Id
                && (r.WasHistoricallyEffectiveOn(asOfDate) || r.EffectiveFrom == asOfDate));

            if (hasReplacementOnSameDate)
            {
                blockingErrors.Add(
                    $"Ambiguous same-day BAC appointment supersession detected on {asOfDate:yyyy-MM-dd} for '{superseded.OfficialName}' in committee '{targetCommittee.Code}'. Confirm effective dates before finalizing.");
            }
        }

        var historicallyValid = standingCandidates
            .Where(a => a.WasHistoricallyEffectiveOn(asOfDate))
            .OrderBy(a => GetRoleDisplayOrder(a.AppointmentRole))
            .ThenBy(a => a.OfficialName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (historicallyValid.Count == 0)
        {
            blockingErrors.Add(
                $"No historically effective BAC appointments exist for committee '{targetCommittee.Code}' ({targetCommittee.Name}) as of {asOfDate:yyyy-MM-dd}.");
        }
        else if (!historicallyValid.Any(a => a.AppointmentRole is BACAppointmentRole.Chairperson or BACAppointmentRole.ViceChairperson))
        {
            warnings.Add(
                $"Committee '{targetCommittee.Code}' has no active Chairperson or Vice-Chairperson effective as of {asOfDate:yyyy-MM-dd}.");
        }

        var committeePrefix = FormatCommitteePrefix(targetCommittee);
        var mappedMembers = historicallyValid
            .Select((a, idx) => new BacResolutionSignatoryEntry
            {
                AppointmentId = a.Id,
                FullName = a.OfficialName,
                Position = a.OfficialPosition ?? string.Empty,
                RoleLabel = FormatAppointmentRoleLabel(committeePrefix, a),
                AppointmentRole = a.AppointmentRole.ToString(),
                Order = idx + 1
            })
            .ToList();

        return new ResolvedBacResolutionSignatories
        {
            Snapshot = new BacResolutionSignatorySnapshot
            {
                SchemaVersion = 1,
                SourceMode = BacResolutionSignatorySourceMode.Appointments,
                CommitteeId = targetCommittee.Id,
                CommitteeCode = targetCommittee.Code,
                CommitteeName = targetCommittee.Name,
                ResolvedAsOfDate = asOfDate,
                EndUserRepName = endUserRepName,
                EndUserRepPosition = endUserRepPosition,
                TechRepName = techRepName,
                TechRepPosition = techRepPosition,
                BacMembers = mappedMembers,
                HeadOfAgencyName = headOfAgencyName,
                HeadOfAgencyTitle = headOfAgencyTitle
            },
            Warnings = warnings,
            BlockingErrors = blockingErrors
        };
    }

    private async Task<(string Name, string Title)> ResolveHopeAsync(
        ProcurementProject project,
        Guid? officeId,
        string? explicitApproverName,
        CancellationToken cancellationToken)
    {
        var latestApprovedEvent = project.ApprovalEvents?
            .Where(e => !e.IsDeleted &&
                        (string.Equals(e.Action, "Approved", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Action, "Approve", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => e.Timestamp)
            .FirstOrDefault();

        var wf = await DocumentSignatoryResolver.ResolveWorkflowApproversAsync(
            unitOfWork, officeId.HasValue && officeId.Value != Guid.Empty ? officeId : null, null, null, cancellationToken);

        var name = !string.IsNullOrWhiteSpace(explicitApproverName)
            ? explicitApproverName
            : (!string.IsNullOrWhiteSpace(latestApprovedEvent?.ActorName)
                ? latestApprovedEvent.ActorName
                : (!string.IsNullOrWhiteSpace(wf.FinalApprover?.FullName)
                    ? wf.FinalApprover.FullName
                    : (configuration["BacDocument:HeadOfAgencyName"] ?? string.Empty)));

        var title = !string.IsNullOrWhiteSpace(wf.FinalApprover?.PositionTitle)
            ? wf.FinalApprover.PositionTitle
            : (configuration["BacDocument:HeadOfAgencyTitle"] ?? "HEAD OF THE PROCURING ENTITY");

        return (name, title);
    }

    private static int GetRoleDisplayOrder(BACAppointmentRole role) => role switch
    {
        BACAppointmentRole.RegularMember => 1,
        BACAppointmentRole.ViceChairperson => 2,
        BACAppointmentRole.Chairperson => 3,
        _ => 99
    };

    private static string FormatCommitteePrefix(BACCommittee committee)
    {
        if (!string.IsNullOrWhiteSpace(committee.Code))
        {
            return committee.Code.Replace('-', ' ').Trim();
        }
        return "BAC";
    }

    private static string FormatAppointmentRoleLabel(string committeePrefix, BACAppointment appointment)
    {
        if (!string.IsNullOrWhiteSpace(appointment.CustomRoleLabel))
            return appointment.CustomRoleLabel.Trim();

        var roleName = appointment.AppointmentRole switch
        {
            BACAppointmentRole.Chairperson => "Chairperson",
            BACAppointmentRole.ViceChairperson => "Vice-Chairperson",
            BACAppointmentRole.RegularMember => "Regular Member",
            BACAppointmentRole.ProvisionalMember => "Provisional Member",
            _ => appointment.AppointmentRole.ToString()
        };

        return $"{committeePrefix} {roleName}";
    }

    private static BacResolutionSignatorySnapshot BuildEmptySnapshot(
        BacResolutionSignatorySourceMode sourceMode,
        Guid? committeeId,
        string? committeeCode,
        string? committeeName,
        DateOnly asOfDate,
        string endUserRepName,
        string endUserRepPosition,
        string techRepName,
        string techRepPosition,
        string headOfAgencyName,
        string headOfAgencyTitle) => new()
    {
        SchemaVersion = 1,
        SourceMode = sourceMode,
        CommitteeId = committeeId,
        CommitteeCode = committeeCode,
        CommitteeName = committeeName,
        ResolvedAsOfDate = asOfDate,
        EndUserRepName = endUserRepName,
        EndUserRepPosition = endUserRepPosition,
        TechRepName = techRepName,
        TechRepPosition = techRepPosition,
        BacMembers = [],
        HeadOfAgencyName = headOfAgencyName,
        HeadOfAgencyTitle = headOfAgencyTitle
    };

    private static BacResolutionSignatorySnapshot? DeserializeSnapshot(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<BacResolutionSignatorySnapshot>(json, snapshotJsonOptions);
        }
        catch
        {
            return null;
        }
    }
}

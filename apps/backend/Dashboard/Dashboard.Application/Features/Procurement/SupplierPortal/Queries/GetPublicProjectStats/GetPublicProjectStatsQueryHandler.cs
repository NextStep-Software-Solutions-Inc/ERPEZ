using ERPEZ.Application.Features.Procurement.SupplierPortal.Dtos;
using ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjects;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetPublicProjectStats;

public class GetPublicProjectStatsQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetPublicProjectStatsQuery, ApiResponse<PublicProjectStatsDto>>
{
    public async Task<ApiResponse<PublicProjectStatsDto>> Handle(
        GetPublicProjectStatsQuery request, CancellationToken cancellationToken)
    {
        var projects = (await unitOfWork.ProcurementProjectRepository.Query()
            .Include(p => p.BiddingDocuments.Where(d => !d.IsDeleted))
            .Include(p => p.BiddingRounds.Where(r => !r.IsDeleted))
            .Include(p => p.ProcurementMode)
            .Include(p => p.ConsolidatedPR)
            .Include(p => p.BiddingActivitySchedules)
                .ThenInclude(s => s.ProcurementActivityType)
            .Where(p => !p.IsDeleted && (
                p.BiddingDocuments.Any(d => !d.IsDeleted && d.Status == "Posted")
                || p.Status == "Posted"
                || p.Status == "ROUTED_TO_PORTAL"
                || p.Status == "Active"
                || p.Status == "Published"
                || p.Status == "Open"
                || p.Status == "ClosingSoon"
                || p.Status == "Closed"))
            .ToListAsync(cancellationToken));

        var roundValidator = new ERPEZ.Application.Services.BiddingRoundContextValidator(unitOfWork);
        var allowedListingStatuses = new[] { "Posted", "ROUTED_TO_PORTAL", "Active", "Published", "Open", "ClosingSoon", "Closed" };
        projects = projects.Where(p =>
        {
            var activeRound = p.BiddingRounds.FirstOrDefault(r => !r.IsDeleted && r.Status == BiddingRoundStatus.Active);
            var isCompetitive = roundValidator.IsCompetitiveBiddingMode(p.ProcurementMode?.Name);
            return ERPEZ.Application.Services.BiddingRoundContextValidator.IsPubliclyVisibleForPortal(
                p, activeRound, isCompetitive, allowedListingStatuses);
        }).ToList();

        var nowUtc = DateTime.UtcNow;

        DateTime? GetProjectDeadline(ProcurementProject p)
        {
            var activeRound = p.BiddingRounds.FirstOrDefault(r => !r.IsDeleted && r.Status == BiddingRoundStatus.Active);
            var schedule = p.BiddingActivitySchedules
                .FirstOrDefault(s => !s.IsDeleted &&
                                     s.ProcurementActivityType?.SystemRole == ProcurementActivitySystemRole.SubmissionOpeningOfBids &&
                                     (activeRound == null || s.BiddingRoundId == activeRound.Id));
            return schedule != null
                ? (schedule.EndDate != default ? (DateTime?)schedule.EndDate : schedule.StartDate)
                : null;
        }

        bool IsProjectClosed(ProcurementProject p)
        {
            if (string.Equals(p.Status, "Closed", StringComparison.OrdinalIgnoreCase)) return true;
            var dl = GetProjectDeadline(p);
            return dl.HasValue && dl.Value < nowUtc;
        }

        bool IsProjectClosingSoon(ProcurementProject p)
        {
            if (IsProjectClosed(p)) return false;
            if (string.Equals(p.Status, "ClosingSoon", StringComparison.OrdinalIgnoreCase)) return true;
            var dl = GetProjectDeadline(p);
            return dl.HasValue && dl.Value <= nowUtc.AddDays(3);
        }

        var activeProjects = projects.Where(p => !IsProjectClosed(p)).ToList();

        string? ResolveModeName(ProcurementProject p)
        {
            var activeRound = p.BiddingRounds.FirstOrDefault(r => !r.IsDeleted && r.Status == BiddingRoundStatus.Active);
            return activeRound?.SnapshotProcurementModeName ?? p.ProcurementMode?.Name;
        }

        var svpCount = activeProjects.Count(p => GetPublicProjectsQueryHandler.IsSvp(ResolveModeName(p), p.ContractNo));
        var publicBiddingCount = activeProjects.Count(p => GetPublicProjectsQueryHandler.IsPublicBidding(ResolveModeName(p), p.ContractNo));
        var closedProjectCount = projects.Count(IsProjectClosed);
        var closingSoonProjectCount = projects.Count(IsProjectClosingSoon);

        // Include Approved RFQs (posted to public portal under Alternative Methods)
        var approvedRfqs = await unitOfWork.RFQRepository.Query()
            .Include(r => r.ModeOfProcurement)
            .Where(r => !r.IsDeleted && r.Status == StatusEnum.Approved)
            .ToListAsync(cancellationToken);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var isRfqClosed = (RFQ r) => r.Deadline.HasValue && r.Deadline.Value < today;
        var isRfqClosingSoon = (RFQ r) => r.Deadline.HasValue && !isRfqClosed(r) && r.Deadline.Value <= today.AddDays(3);

        var activeRfqs = approvedRfqs.Where(r => !isRfqClosed(r)).ToList();

        var svpRfqCount = activeRfqs.Count(r => GetPublicProjectsQueryHandler.IsSvp(r.ModeOfProcurement?.Name, r.RFQNumber));
        var closingSoonRfqCount = approvedRfqs.Count(isRfqClosingSoon);
        var closedRfqCount = approvedRfqs.Count(isRfqClosed);

        return ApiResponse<PublicProjectStatsDto>.Success(new PublicProjectStatsDto
        {
            ActiveProjects        = activeProjects.Count + activeRfqs.Count,
            PublicBidding         = publicBiddingCount,
            SmallValueProcurement = svpCount + svpRfqCount,
            ClosingSoon           = closingSoonProjectCount + closingSoonRfqCount,
            Closed                = closedProjectCount + closedRfqCount
        });
    }
}
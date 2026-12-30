using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Dtos;
using ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetBiddingScheduleByResolutionId;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace ERPEZ.Application.Features.Procurement.BiddingSchedules.Queries.GetAllBiddingSchedules;

public record GetAllBiddingSchedulesQuery() : IRequest<ApiResponse<List<BiddingScheduleResponse>>>;

public class GetAllBiddingSchedulesQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetAllBiddingSchedulesQuery, ApiResponse<List<BiddingScheduleResponse>>>
{
    public async Task<ApiResponse<List<BiddingScheduleResponse>>> Handle(
        GetAllBiddingSchedulesQuery request,
        CancellationToken cancellationToken)
    {
        var allSchedules = await unitOfWork.BiddingActivityScheduleRepository.Query()
            .Include(s => s.BiddingRound)
            .Where(s => !s.IsDeleted)
            .ToListAsync(cancellationToken);

        var resolutions = await unitOfWork.BACResolutionRepository.ToListAsync(
            unitOfWork.BACResolutionRepository.Query(), cancellationToken);

        var resolutionMap = resolutions.ToDictionary(r => r.Id);

        var byResolution = allSchedules
            .Where(s => s.BACResolutionId.HasValue)
            .GroupBy(s => s.BACResolutionId!.Value);

        var result = new List<BiddingScheduleResponse>();

        foreach (var resGroup in byResolution)
        {
            if (!resolutionMap.TryGetValue(resGroup.Key, out var resolution))
                continue;

            // Phase A.2.1b (C-3): Group by distinct non-null BiddingRoundId within a resolution,
            // attaching project-level post-award milestones (BiddingRoundId == null) to each round card
            // instead of emitting an orphan duplicate schedule card for BiddingRoundId == null.
            var roundIds = resGroup
                .Where(s => s.BiddingRoundId.HasValue)
                .Select(s => s.BiddingRoundId!.Value)
                .Distinct()
                .ToList();

            var postAwardOrUnscoped = resGroup.Where(s => !s.BiddingRoundId.HasValue).ToList();

            if (roundIds.Count == 0)
            {
                var milestones = postAwardOrUnscoped.OrderBy(s => s.MilestoneOrder).ToList();
                if (milestones.Count == 0) continue;
                result.Add(GetBiddingScheduleByResolutionIdQueryHandler.MapToResponse(resolution, milestones, milestones[0]));
            }
            else
            {
                foreach (var roundId in roundIds)
                {
                    var milestones = resGroup
                        .Where(s => s.BiddingRoundId == roundId)
                        .Concat(postAwardOrUnscoped)
                        .OrderBy(s => s.MilestoneOrder)
                        .ToList();
                    if (milestones.Count == 0) continue;
                    result.Add(GetBiddingScheduleByResolutionIdQueryHandler.MapToResponse(resolution, milestones, milestones[0]));
                }
            }
        }

        return ApiResponse<List<BiddingScheduleResponse>>.Success(result, "All bidding schedules retrieved.");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Dtos;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetProjectBiddingRounds;

public record GetProjectBiddingRoundsQuery(Guid ProjectId)
    : IRequest<ApiResponse<List<BiddingRoundSummaryDto>>>;

public class GetProjectBiddingRoundsQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetProjectBiddingRoundsQuery, ApiResponse<List<BiddingRoundSummaryDto>>>
{
    public async Task<ApiResponse<List<BiddingRoundSummaryDto>>> Handle(
        GetProjectBiddingRoundsQuery request,
        CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var rounds = await unitOfWork.BiddingRoundRepository
            .GetByProjectIdAsync(project.Id, cancellationToken);

        var result = rounds
            .OrderBy(r => r.RoundNumber)
            .Select(r => new BiddingRoundSummaryDto
            {
                Id = r.Id,
                ProcurementProjectId = r.ProcurementProjectId,
                RoundNumber = r.RoundNumber,
                Status = r.Status,
                StatusName = r.Status.ToString(),
                SnapshotABC = r.SnapshotABC,
                SnapshotProcurementModeId = r.SnapshotProcurementModeId,
                SnapshotProcurementModeName = r.SnapshotProcurementModeName,
                SnapshotCapturedAtUtc = r.SnapshotCapturedAtUtc,
                ActivatedAtUtc = r.ActivatedAtUtc,
                ActivatedBy = r.ActivatedBy,
                ClosedAtUtc = r.ClosedAtUtc,
                ClosedBy = r.ClosedBy,
                ClosureReason = r.ClosureReason
            })
            .ToList();

        return ApiResponse<List<BiddingRoundSummaryDto>>.Success(result);
    }
}

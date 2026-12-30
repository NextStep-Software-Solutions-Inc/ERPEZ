using System;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Application.Features.Procurement.BiddingRounds.Dtos;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Application.Services;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.BiddingRounds.Queries.GetBiddingRoundById;

public record GetBiddingRoundByIdQuery(Guid ProjectId, Guid RoundId)
    : IRequest<ApiResponse<BiddingRoundDetailDto>>;

public class GetBiddingRoundByIdQueryHandler(
    IUnitOfWork unitOfWork,
    IBiddingRoundContextValidator? roundContextValidator = null)
    : IRequestHandler<GetBiddingRoundByIdQuery, ApiResponse<BiddingRoundDetailDto>>
{
    public async Task<ApiResponse<BiddingRoundDetailDto>> Handle(
        GetBiddingRoundByIdQuery request,
        CancellationToken cancellationToken)
    {
        var project = await unitOfWork.ProcurementProjectRepository
            .GetByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        var validator = roundContextValidator ?? new BiddingRoundContextValidator(unitOfWork);
        var round = await validator.ResolveAndValidateAsync(
            project.Id,
            request.RoundId,
            BiddingRoundStageRequirement.ReadOnly,
            cancellationToken);

        var submissions = await unitOfWork.BiddingSubmissionRepository
            .FindAllAsync(s => s.ProcurementProjectId == project.Id && s.BiddingRoundId == round.Id && !s.IsDeleted, cancellationToken);

        var evaluations = await unitOfWork.BiddingEvaluationRepository
            .FindAllAsync(e => e.ProcurementProjectId == project.Id && e.BiddingRoundId == round.Id && !e.IsDeleted, cancellationToken);

        var awardRecs = await unitOfWork.BiddingAwardRecommendationRepository
            .FindAllAsync(a => a.ProcurementProjectId == project.Id && a.BiddingRoundId == round.Id && !a.IsDeleted, cancellationToken);

        var dto = new BiddingRoundDetailDto
        {
            Id = round.Id,
            ProcurementProjectId = round.ProcurementProjectId,
            RoundNumber = round.RoundNumber,
            Status = round.Status,
            StatusName = round.Status.ToString(),
            SnapshotABC = round.SnapshotABC,
            SnapshotProcurementModeId = round.SnapshotProcurementModeId,
            SnapshotProcurementModeName = round.SnapshotProcurementModeName,
            SnapshotFundSourceId = round.SnapshotFundSourceId,
            SnapshotFundSourceName = round.SnapshotFundSourceName,
            SnapshotProcurementScope = round.SnapshotProcurementScope,
            SnapshotSourceType = round.SnapshotSourceType,
            SnapshotSourceReference = round.SnapshotSourceReference,
            SnapshotSourceVersion = round.SnapshotSourceVersion,
            SnapshotCapturedAtUtc = round.SnapshotCapturedAtUtc,
            ActivatedAtUtc = round.ActivatedAtUtc,
            ActivatedBy = round.ActivatedBy,
            ClosedAtUtc = round.ClosedAtUtc,
            ClosedBy = round.ClosedBy,
            ClosureReason = round.ClosureReason,
            SubmissionCount = submissions.Count,
            HasEvaluation = evaluations.Count > 0,
            HasAwardRecommendation = awardRecs.Count > 0
        };

        return ApiResponse<BiddingRoundDetailDto>.Success(dto);
    }
}

using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.SupplierPortal.Queries.GetBidNoticeDownloadUrl;

public class GetBidNoticeDownloadUrlQueryHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<GetBidNoticeDownloadUrlQuery, ApiResponse<string>>
{
    private static readonly string[] allowedPublicStatuses =
        ["Open", "ClosingSoon", "Published", "ROUTED_TO_PORTAL", "Active", "Posted"];

    private static readonly HashSet<string> unpublishedOrClosedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Closed", "Cancelled", "Draft", "Withdrawn", "Suspended"
    };

    public async Task<ApiResponse<string>> Handle(
        GetBidNoticeDownloadUrlQuery request, CancellationToken cancellationToken)
    {
        // WP-0.3A.1 H5: Verify parent project is deliberately published before exposing any bid notice document.
        var project = await unitOfWork.ProcurementProjectRepository
            .GetWithPublicDetailsByIdAsync(request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Procurement project not found.");

        if (unpublishedOrClosedStatuses.Contains(project.Status ?? string.Empty))
            throw new ForbiddenException("Bid notice documents are not available for unpublished, closed, or cancelled projects.");

        var roundValidator = new ERPEZ.Application.Services.BiddingRoundContextValidator(unitOfWork);
        var isCompetitive = roundValidator.IsCompetitiveBiddingMode(project.ProcurementMode?.Name);
        var activeRound = project.BiddingRounds
            .FirstOrDefault(r => !r.IsDeleted && r.Status == ERPEZ.Domain.Enums.BiddingRoundStatus.Active);

        var isPubliclyVisible = ERPEZ.Application.Services.BiddingRoundContextValidator.IsPubliclyVisibleForPortal(
            project, activeRound, isCompetitive, allowedPublicStatuses);

        if (!isPubliclyVisible)
            throw new ForbiddenException("This procurement project has not been published to the public portal.");

        var checklistItem = await unitOfWork.ProjectDocumentChecklistRepository
            .GetByIdWithMasterTypeAsync(request.ChecklistItemId, request.ProjectId, cancellationToken)
            ?? throw new NotFoundException("Bid notice not found.");

        var fileUrl = checklistItem.CustomTemplateFileUrl ?? checklistItem.MasterDocumentType?.TemplateFileUrl;

        if (string.IsNullOrWhiteSpace(fileUrl))
            throw new NotFoundException("No downloadable file is attached to this bid notice.");

        return ApiResponse<string>.Success(fileUrl);
    }
}

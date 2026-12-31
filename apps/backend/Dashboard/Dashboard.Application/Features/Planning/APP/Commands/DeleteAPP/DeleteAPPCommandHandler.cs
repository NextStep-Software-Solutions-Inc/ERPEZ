using System.Linq;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Planning.APP.Commands.DeleteAPP;

public class DeleteAPPCommandHandler(IUnitOfWork unitOfWork) : IRequestHandler<DeleteAPPCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(DeleteAPPCommand request, CancellationToken cancellationToken)
    {
        var app = await unitOfWork.APPRepository.GetByIdAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("APP not found.");

        if (app.Status == Domain.Enums.StatusEnum.Approved)
            throw new ValidationException("Cannot delete an approved Annual Procurement Plan (APP).");

        // Phase A.1.1 / Baseline AD-12: Block deletion if any retained ProcurementProject references an item of this APP.
        if (unitOfWork.APPItemRepository != null && unitOfWork.ProcurementProjectRepository != null)
        {
            var appItems = await unitOfWork.APPItemRepository.FindAllAsync(i => i.APPId == app.Id, cancellationToken);
            var appItemIds = appItems.Select(i => i.Id).ToList();
            if (appItemIds.Count > 0)
            {
                var referencedProject = await unitOfWork.ProcurementProjectRepository.FindAsync(
                    p => !p.IsDeleted && (
                        (p.APPItemId.HasValue && appItemIds.Contains(p.APPItemId.Value)) ||
                        p.APPItemLinks.Any(l => appItemIds.Contains(l.APPItemId))),
                    cancellationToken);

                if (referencedProject != null)
                {
                    throw new ConflictException(
                        $"Cannot delete APP because one or more of its items are referenced by Procurement Project '{referencedProject.Title}'.");
                }
            }
        }

        unitOfWork.APPRepository.Remove(app);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<bool>.Success(true, "APP deleted successfully.");
    }
}

using System.Linq;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Planning.APPItem.Commands.DeleteAPPItem;

public class DeleteAPPItemCommandHandler(IUnitOfWork unitOfWork) : IRequestHandler<DeleteAPPItemCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(DeleteAPPItemCommand request, CancellationToken cancellationToken)
    {
        var entity = await unitOfWork.APPItemRepository.GetByIdAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("APP item not found.");

        // Phase A.1.1 / Baseline AD-12: Block destructive deletion if ANY retained ProcurementProject
        // (including Completed or Cancelled historical projects) references this APP Item.
        if (unitOfWork.ProcurementProjectRepository != null)
        {
            var referencedProject = await unitOfWork.ProcurementProjectRepository.FindAsync(
                p => !p.IsDeleted && (
                    p.APPItemId == entity.Id ||
                    p.APPItemLinks.Any(l => l.APPItemId == entity.Id)),
                cancellationToken);

            if (referencedProject != null)
            {
                throw new ConflictException(
                    $"Cannot delete APP item because it is referenced by Procurement Project '{referencedProject.Title}'. Historical procurement sources must be retained.");
            }
        }

        unitOfWork.APPItemRepository.Remove(entity);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<bool>.Success(true, "APP item deleted successfully.");
    }
}

using ERPEZ.Application.Features.Planning.PPMP.Common;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Exceptions;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Planning.PPMPItem.Commands.DeletePPMPItem;

public class DeletePPMPItemCommandHandler(IUnitOfWork unitOfWork) 
    : IRequestHandler<DeletePPMPItemCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(DeletePPMPItemCommand request, CancellationToken cancellationToken)
    {
        var ppmpItem = await unitOfWork.PPMPItemRepository.GetByIdAsync(request.Id, cancellationToken);
        if (ppmpItem == null)
            throw new NotFoundException("PPMP Item not found.");

        var expenditureItem = await unitOfWork.PPMPExpenditureItemRepository.GetByIdAsync(
            ppmpItem.PPMPExpenditureItemId, cancellationToken);
        if (expenditureItem != null)
        {
            var ppmp = await unitOfWork.PPMPRepository.GetByIdAsync(expenditureItem.PPMPId, cancellationToken);
            if (ppmp != null && ppmp.Status is Domain.Enums.StatusEnum.Submitted or Domain.Enums.StatusEnum.Approved or Domain.Enums.StatusEnum.ForApproval)
                throw new BadRequestException($"Cannot delete items when PPMP status is {ppmp.Status}.");
        }

        // Soft delete
        ppmpItem.IsDeleted = true;
        ppmpItem.DeletedAt = DateTime.UtcNow;

        unitOfWork.PPMPItemRepository.Update(ppmpItem);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (expenditureItem != null)
        {
            await PPMPBudgetCalculator.RecalculateForPPMPAsync(unitOfWork, expenditureItem.PPMPId, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ApiResponse<Guid>.Success(ppmpItem.Id, "PPMP Item deleted successfully.");
    }
}

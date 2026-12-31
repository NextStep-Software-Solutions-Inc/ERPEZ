using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Exceptions;

namespace ERPEZ.Application.Features.Planning.PPMP.Common;

public static class PPMPBudgetCalculator
{
    public static async Task RecalculateForPPMPItemAsync(IUnitOfWork unitOfWork, Guid ppmpItemId, CancellationToken cancellationToken)
    {
        var ppmpId = await unitOfWork.PPMPItemRepository.GetSingleAsync(
            unitOfWork.PPMPItemRepository.Query(x => x.Id == ppmpItemId)
                .Select(x => (Guid?)x.PPMPExpenditureItem.PPMPId),
            cancellationToken);

        if (!ppmpId.HasValue)
            throw new NotFoundException("PPMP for PPMP Item not found.");

        await RecalculateForPPMPAsync(unitOfWork, ppmpId.Value, cancellationToken);
    }

    public static async Task RecalculateForPPMPAsync(IUnitOfWork unitOfWork, Guid ppmpId, CancellationToken cancellationToken)
    {
        var amounts = await unitOfWork.PPMPItemAllocationRepository.ToListAsync(
            unitOfWork.PPMPItemAllocationRepository.Query(
                x => x.PPMPItem.PPMPExpenditureItem.PPMPId == ppmpId && !x.PPMPItem.IsDeleted)
                .Select(x => x.Amount),
            cancellationToken);

        var ppmp = await unitOfWork.PPMPRepository.GetByIdAsync(ppmpId, cancellationToken)
            ?? throw new NotFoundException("PPMP not found.");

        ppmp.TotalEstimatedBudget = amounts.Sum();
        unitOfWork.PPMPRepository.Update(ppmp);
    }
}
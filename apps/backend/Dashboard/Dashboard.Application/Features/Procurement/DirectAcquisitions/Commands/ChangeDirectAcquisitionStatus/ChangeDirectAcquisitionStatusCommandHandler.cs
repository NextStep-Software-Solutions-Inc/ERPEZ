using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using MediatR;

namespace ERPEZ.Application.Features.Procurement.DirectAcquisitions.Commands.ChangeDirectAcquisitionStatus;

public class ChangeDirectAcquisitionStatusCommandHandler(IUnitOfWork unitOfWork)
    : IRequestHandler<ChangeDirectAcquisitionStatusCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(ChangeDirectAcquisitionStatusCommand command, CancellationToken cancellationToken)
    {
        var da = await unitOfWork.DirectAcquisitionRepository.GetByIdAsync(command.DirectAcquisitionId, cancellationToken);
        if (da == null)
        {
            return ApiResponse<Unit>.Fail("Direct Acquisition record not found.");
        }

        if (!Enum.IsDefined(command.Status))
        {
            return ApiResponse<Unit>.Fail($"Invalid Direct Acquisition status '{command.Status}'.");
        }

        if (da.Status == Domain.Enums.DirectAcquisitionStatusEnum.APPROVED &&
            command.Status != Domain.Enums.DirectAcquisitionStatusEnum.APPROVED)
        {
            return ApiResponse<Unit>.Fail("Cannot change the status of an approved Direct Acquisition.");
        }

        da.Status = command.Status;
        unitOfWork.DirectAcquisitionRepository.Update(da);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, $"Direct Acquisition status updated to {command.Status}.");
    }
}

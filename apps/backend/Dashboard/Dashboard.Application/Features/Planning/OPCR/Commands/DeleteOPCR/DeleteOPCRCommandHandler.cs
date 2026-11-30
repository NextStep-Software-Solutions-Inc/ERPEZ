using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Planning.OPCR.Commands.DeleteOPCR;

public class DeleteOPCRCommandHandler(IUnitOfWork unitOfWork) : IRequestHandler<DeleteOPCRCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(DeleteOPCRCommand request, CancellationToken cancellationToken)
    {
        var opcr = await unitOfWork.OPCRRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken) ?? throw new NotFoundException("OPCR not found.");

        if (opcr.CommitmentStatus.Equals("Approved", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("Cannot delete an approved OPCR.");

        unitOfWork.OPCRRepository.Remove(opcr);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Unit>.Success(Unit.Value, $"OPCR with ID {request.Id} deleted successfully.");
    }
}

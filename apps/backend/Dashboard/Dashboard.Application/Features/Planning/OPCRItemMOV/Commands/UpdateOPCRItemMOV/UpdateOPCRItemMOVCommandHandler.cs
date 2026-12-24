// UpdateOPCRItemMOVCommandHandler.cs
using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Planning.OPCRItemMOV.Commands.UpdateOPCRItemMOV;

public class UpdateOPCRItemMOVCommandHandler(
    IUnitOfWork unitOfWork,
    IFileStorageService fileStorageService,
    IFileRegistryService? fileRegistryService = null)
    : IRequestHandler<UpdateOPCRItemMOVCommand, ApiResponse<Unit>>
{
    public async Task<ApiResponse<Unit>> Handle(
        UpdateOPCRItemMOVCommand request, CancellationToken cancellationToken)
    {
        var entity = await unitOfWork.OPCRItemMOVRepository.GetByIdAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException("OPCR Item MOV not found.");

        var dto = request.Request;

        if (dto.FYActiveKPIMeasurementId.HasValue)
        {
            _ = await unitOfWork.FYActiveKPIMeasurementRepository
                .GetByIdAsync(dto.FYActiveKPIMeasurementId.Value, cancellationToken)
                ?? throw new NotFoundException("FY Active KPI Measurement not found.");

            entity.FYActiveKPIMeasurementId = dto.FYActiveKPIMeasurementId.Value;
        }

        if (dto.RequirementName != null)
            entity.RequirementName = dto.RequirementName;

        var duplicate = await unitOfWork.OPCRItemMOVRepository.FindAsync(
            m => m.Id != entity.Id
              && m.OPCRItemId == entity.OPCRItemId
              && m.FYActiveKPIMeasurementId == entity.FYActiveKPIMeasurementId
              && m.RequirementName == entity.RequirementName,
            cancellationToken);

        if (duplicate != null)
            throw new ConflictException(
                $"A MOV with requirement name '{entity.RequirementName}' already exists for this measurement.");

        // If a new file is provided — promote the NEW file first, persist entity update, then delete old file if unreferenced.
        Guid? previousFileIdToDelete = null;
        if (dto.FileId.HasValue)
        {
            var previousFileId = entity.FileId;

            var (permanentUrl, _) = fileRegistryService != null
                ? await fileRegistryService.PromoteWorkflowFileAsync(dto.FileId.Value, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "OPCRItemMOV", entity.Id, cancellationToken)
                : await fileStorageService.PromoteFileAsync(dto.FileId.Value, cancellationToken);

            entity.FileId      = dto.FileId.Value;
            entity.AttachedUrl = permanentUrl;
            entity.UploadedDate = DateTime.UtcNow;

            if (previousFileId.HasValue && previousFileId.Value != dto.FileId.Value)
            {
                previousFileIdToDelete = previousFileId.Value;
            }
        }

        unitOfWork.OPCRItemMOVRepository.Update(entity);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (previousFileIdToDelete.HasValue)
        {
            if (fileRegistryService != null)
                await fileRegistryService.DeleteWorkflowPermanentFileAsync(previousFileIdToDelete.Value, cancellationToken);
            else
                await fileStorageService.DeletePermanentAsync(previousFileIdToDelete.Value, cancellationToken);
        }

        return ApiResponse<Unit>.Success(Unit.Value, "OPCR Item MOV updated successfully.");
    }
}
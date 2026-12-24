using ERPEZ.Application.Interfaces;
using ERPEZ.Application.Interfaces.Services;
using ERPEZ.Domain.Entities.Storage;
using ERPEZ.Domain.Interfaces;
using ERPEZ.Shared.Common;
using ERPEZ.Shared.Exceptions;
using MediatR;

namespace ERPEZ.Application.Features.Planning.ProcurementItem.Commands.CreateProcurementItem;

public class CreateProcurementItemCommandHandler(
    IUnitOfWork unitOfWork,
    IFileStorageService fileStorageService,
    IFileRegistryService? fileRegistryService = null)
    : IRequestHandler<CreateProcurementItemCommand, ApiResponse<Guid>>
{
    public async Task<ApiResponse<Guid>> Handle(CreateProcurementItemCommand request, CancellationToken cancellationToken)
    {
        // Validate ObjectCode exists
        _ = await unitOfWork.ObjectRepository.GetByIdAsync(request.ObjectCodeId, cancellationToken)
            ?? throw new NotFoundException("Object code not found.");

        // Validate UNSPSCCode exists if provided
        if (request.UNSPSCCodeId.HasValue)
        {
            _ = await unitOfWork.UNSPSCCodeRepository.GetByIdAsync(request.UNSPSCCodeId.Value, cancellationToken)
                ?? throw new NotFoundException("UNSPSC code not found.");
        }

        // Validate UOM exists
        _ = await unitOfWork.UOMRepository.GetByIdAsync(request.UOMId, cancellationToken)
            ?? throw new NotFoundException("Unit of measure not found.");

        // Check for duplicates
        var existing = await unitOfWork.ProcurementItemRepository.FindAsync(
            x => x.Name == request.Name && !x.IsDeleted,
            cancellationToken
        );

        if (existing != null)
            throw new ConflictException($"Procurement item with name '{request.Name}' already exists.");

        var entityId = Guid.NewGuid();
        // Promote image file if provided
        string? imageUrl = null;
        if (request.ImageFileId.HasValue)
        {
            var (promotedUrl, _) = fileRegistryService != null
                ? await fileRegistryService.PromoteWorkflowFileAsync(request.ImageFileId.Value, FileAccessScope.TenantInternal, FileConfidentialityLevel.Internal, "ProcurementItem", entityId, cancellationToken)
                : await fileStorageService.PromoteFileAsync(request.ImageFileId.Value, cancellationToken);
            imageUrl = promotedUrl;
        }

        var entity = new Domain.Entities.Planning.ProcurementItem
        {
            Id = entityId,
            Name = request.Name,
            Specifications = request.Specifications,
            Type = request.Type,
            IsCSE = request.IsCSE,
            ItemLife = request.ItemLife,
            ProductCode = request.ProductCode,
            ImageURL = imageUrl,
            ObjectCodeId = request.ObjectCodeId,
            UNSPSCCodeId = request.UNSPSCCodeId,
            UOMId = request.UOMId,
            IsActive = true
        };

        await unitOfWork.ProcurementItemRepository.AddAsync(entity, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ApiResponse<Guid>.Success(entity.Id, "Procurement item created successfully.");
    }
}
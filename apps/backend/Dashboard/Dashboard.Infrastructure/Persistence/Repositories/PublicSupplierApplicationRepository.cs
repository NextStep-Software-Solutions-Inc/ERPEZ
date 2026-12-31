// PublicSupplierApplicationRepository.cs
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Sieve.Services;

namespace ERPEZ.Infrastructure.Persistence.Repositories;

public class PublicSupplierApplicationRepository
    : Repository<PublicSupplierApplication>, IPublicSupplierApplicationRepository
{
    private readonly ApplicationDbContext context;

    public PublicSupplierApplicationRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }

    public async Task<PublicSupplierApplication?> GetWithDocumentsByIdAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var activeTenantId = context.CurrentTenantId;

        // Phase A.2.1b (H-1): Anonymous status lookups may run without X-Tenant-Id (activeTenantId == null).
        // Enforce explicit tenant, soft-delete, and project-ownership consistency when bypassing global filters;
        // callers additionally enforce constant-time X-Applicant-Tin verification returning uniform 404.
        var application = await context.Set<PublicSupplierApplication>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(a => a.ProcurementProject)
            .Include(a => a.BiddingRound)
            .Include(a => a.UploadedDocuments.Where(d => !d.IsDeleted))
                .ThenInclude(d => d.ChecklistItem)
                    .ThenInclude(c => c.MasterDocumentType)
            .FirstOrDefaultAsync(
                a => a.Id == id &&
                     !a.IsDeleted &&
                     (!activeTenantId.HasValue || a.TenantId == activeTenantId.Value) &&
                     a.ProcurementProject != null &&
                     !a.ProcurementProject.IsDeleted &&
                     a.ProcurementProject.TenantId == a.TenantId,
                cancellationToken);

        if (application != null)
        {
            if (application.BiddingRound != null &&
                (application.BiddingRound.IsDeleted ||
                 application.BiddingRound.TenantId != application.TenantId ||
                 application.BiddingRound.ProcurementProjectId != application.ProcurementProjectId))
            {
                application.BiddingRound = null;
            }

            application.UploadedDocuments = application.UploadedDocuments
                .Where(d => !d.IsDeleted && d.TenantId == application.TenantId)
                .ToList();
        }

        return application;
    }

    public async Task<bool> ExistsAsync(Guid projectId, string tinNumber, CancellationToken cancellationToken)
        => await context.Set<PublicSupplierApplication>()
            .AnyAsync(a => a.ProcurementProjectId == projectId
                        && a.TinNumber == tinNumber
                        && !a.IsDeleted, cancellationToken);

    public async Task<bool> ExistsInRoundAsync(Guid biddingRoundId, string tinNumber, CancellationToken cancellationToken = default)
        => await context.Set<PublicSupplierApplication>()
            .AnyAsync(a => a.BiddingRoundId == biddingRoundId
                        && a.TinNumber == tinNumber
                        && !a.IsDeleted, cancellationToken);

    public async Task<bool> ExistsInRoundAsync(Guid tenantId, Guid biddingRoundId, string tinNumber, CancellationToken cancellationToken = default)
        => await context.Set<PublicSupplierApplication>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.TenantId == tenantId
                        && a.BiddingRoundId == biddingRoundId
                        && a.TinNumber == tinNumber
                        && !a.IsDeleted, cancellationToken);

    public async Task<bool> ExistsWithoutRoundAsync(Guid tenantId, Guid projectId, string tinNumber, CancellationToken cancellationToken = default)
        => await context.Set<PublicSupplierApplication>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.TenantId == tenantId
                        && a.ProcurementProjectId == projectId
                        && a.BiddingRoundId == null
                        && a.TinNumber == tinNumber
                        && !a.IsDeleted, cancellationToken);
}
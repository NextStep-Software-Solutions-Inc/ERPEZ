using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Enums;
using ERPEZ.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Sieve.Services;

namespace ERPEZ.Infrastructure.Persistence.Repositories;

public class BiddingRoundRepository : Repository<BiddingRound>, IBiddingRoundRepository
{
    private readonly ApplicationDbContext context;

    public BiddingRoundRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }

    public async Task<BiddingRound?> GetByProjectAndRoundNumberAsync(
        Guid procurementProjectId,
        int roundNumber,
        CancellationToken cancellationToken = default)
    {
        return await context.Set<BiddingRound>()
            .FirstOrDefaultAsync(
                r => r.ProcurementProjectId == procurementProjectId && r.RoundNumber == roundNumber && !r.IsDeleted,
                cancellationToken);
    }

    public async Task<BiddingRound?> GetActiveOrDraftByProjectAsync(
        Guid procurementProjectId,
        CancellationToken cancellationToken = default)
    {
        return await context.Set<BiddingRound>()
            .Where(r => r.ProcurementProjectId == procurementProjectId
                        && !r.IsDeleted
                        && (r.Status == BiddingRoundStatus.Draft || r.Status == BiddingRoundStatus.Active))
            .OrderByDescending(r => r.RoundNumber)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<List<BiddingRound>> GetByProjectIdAsync(
        Guid procurementProjectId,
        CancellationToken cancellationToken = default)
    {
        return await context.Set<BiddingRound>()
            .Where(r => r.ProcurementProjectId == procurementProjectId && !r.IsDeleted)
            .OrderBy(r => r.RoundNumber)
            .ToListAsync(cancellationToken);
    }

    public async Task<BiddingRound> EnsureRound1Async(
        ProcurementProject project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);

        // Serialize concurrent Round 1 creation against the parent ProcurementProject row on PostgreSQL.
        if (context.Database.IsRelational())
        {
            await context.Database.ExecuteSqlRawAsync(
                "SELECT \"Id\" FROM procurement.\"ProcurementProjects\" WHERE \"Id\" = {0} FOR UPDATE",
                [project.Id],
                cancellationToken);
        }

        // Check tracked local entities first (handles uncommitted Round 1 created in the same UoW)
        var tracked = context.Set<BiddingRound>().Local
            .FirstOrDefault(r => r.ProcurementProjectId == project.Id && r.RoundNumber == 1 && !r.IsDeleted);
        if (tracked != null)
        {
            return tracked;
        }

        var existing = await GetByProjectAndRoundNumberAsync(project.Id, 1, cancellationToken);
        if (existing != null)
        {
            return existing;
        }

        var sourceReference = project.SourceType == ProcurementProjectSourceType.ConsolidatedPR
            ? (project.ConsolidatedPR?.CPRNumber ?? project.ConsolidatedPRId?.ToString())
            : (project.APPItem?.APP?.APPNumber ?? project.APPItemId?.ToString());

        var sourceVersion = project.SourceType == ProcurementProjectSourceType.ConsolidatedPR
            ? (project.ConsolidatedPR?.UpdatedAt ?? project.ConsolidatedPR?.CreatedAt)?.ToString("O")
            : (project.APPItem?.APP?.VersionNumber.HasValue == true
                ? $"v{project.APPItem.APP.VersionNumber.Value}"
                : (project.APPItem?.UpdatedAt ?? project.APPItem?.CreatedAt)?.ToString("O"));

        var round1 = BiddingRound.CreateRound1(
            procurementProjectId: project.Id,
            tenantId: project.TenantId,
            snapshotAbc: project.ABC,
            snapshotProcurementModeId: project.ProcurementModeId,
            snapshotProcurementModeName: project.ProcurementMode?.Name,
            snapshotFundSourceId: project.APPItem?.FundSourceId,
            snapshotFundSourceName: project.APPItem?.FundSource?.Name,
            snapshotProcurementScope: !string.IsNullOrWhiteSpace(project.ScopeOfWork) ? project.ScopeOfWork : project.Title,
            snapshotSourceType: project.SourceType,
            snapshotSourceReference: sourceReference,
            snapshotSourceVersion: sourceVersion);

        await context.Set<BiddingRound>().AddAsync(round1, cancellationToken);
        return round1;
    }
}

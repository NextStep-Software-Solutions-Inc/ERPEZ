using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;

namespace ERPEZ.Domain.Interfaces;

public interface IBiddingRoundRepository : IRepository<BiddingRound>
{
    Task<BiddingRound?> GetByProjectAndRoundNumberAsync(
        Guid procurementProjectId,
        int roundNumber,
        CancellationToken cancellationToken = default);

    Task<BiddingRound?> GetActiveOrDraftByProjectAsync(
        Guid procurementProjectId,
        CancellationToken cancellationToken = default);

    Task<List<BiddingRound>> GetByProjectIdAsync(
        Guid procurementProjectId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires a parent ProcurementProject row lock (SELECT ... FOR UPDATE on PostgreSQL)
    /// and returns existing Round 1 or creates Round 1 with a procurement context snapshot if absent.
    /// Prevents concurrent duplicate Round 1 creation.
    /// </summary>
    Task<BiddingRound> EnsureRound1Async(
        ProcurementProject project,
        CancellationToken cancellationToken = default);
}

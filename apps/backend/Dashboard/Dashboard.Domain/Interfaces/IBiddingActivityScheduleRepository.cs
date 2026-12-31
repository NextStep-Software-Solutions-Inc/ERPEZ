using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;

namespace ERPEZ.Domain.Interfaces;

public interface IBiddingActivityScheduleRepository : IRepository<BiddingActivitySchedule>
{
    /// <summary>
    /// Returns true if any non-deleted BidOpeningRecord references any of the provided schedule IDs.
    /// Protects historical bid-opening schedules from destructive modification or deletion.
    /// </summary>
    Task<bool> IsReferencedByBidOpeningAsync(IEnumerable<Guid> scheduleIds, CancellationToken cancellationToken = default);
}

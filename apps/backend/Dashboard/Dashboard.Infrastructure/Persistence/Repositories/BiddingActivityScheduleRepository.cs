using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;
using ERPEZ.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Sieve.Services;

namespace ERPEZ.Infrastructure.Persistence.Repositories;

public class BiddingActivityScheduleRepository : Repository<BiddingActivitySchedule>, IBiddingActivityScheduleRepository
{
    private readonly ApplicationDbContext context;

    public BiddingActivityScheduleRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }

    public async Task<bool> IsReferencedByBidOpeningAsync(IEnumerable<Guid> scheduleIds, CancellationToken cancellationToken = default)
    {
        var ids = scheduleIds?.Distinct().ToList();
        if (ids == null || ids.Count == 0)
        {
            return false;
        }

        return await context.Set<BidOpeningRecord>()
            .AnyAsync(b => !b.IsDeleted && ids.Contains(b.BiddingActivityScheduleId), cancellationToken);
    }
}

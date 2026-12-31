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

public class BACCommitteeRepository : Repository<BACCommittee>, IBACCommitteeRepository
{
    private readonly ApplicationDbContext context;

    public BACCommitteeRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }
    public async Task<List<BACCommittee>> GetAllWithAppointmentsAsync(bool activeOnly = false, CancellationToken cancellationToken = default)
    {
        var query = context.Set<BACCommittee>()
            .Include(c => c.Appointments.Where(a => !a.IsDeleted))
            .Where(c => !c.IsDeleted);

        if (activeOnly)
            query = query.Where(c => c.IsActive);

        return await query.OrderBy(c => c.Name).ToListAsync(cancellationToken);
    }
}

public class BACAppointmentRepository : Repository<BACAppointment>, IBACAppointmentRepository
{
    private readonly ApplicationDbContext context;

    public BACAppointmentRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }
    public async Task<BACAppointment?> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACAppointment>()
            .Include(a => a.Committee)
            .Include(a => a.User)
            .Include(a => a.SupersedesAppointment)
            .Include(a => a.ProjectAssignments.Where(pa => !pa.IsDeleted))
                .ThenInclude(pa => pa.ProcurementProject)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.Id == id && !a.IsDeleted, cancellationToken);
    }

    public async Task<List<BACAppointment>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACAppointment>()
            .Include(a => a.Committee)
            .Include(a => a.ProjectAssignments.Where(pa => !pa.IsDeleted))
            .Where(a => a.TenantId == tenantId && !a.IsDeleted)
            .OrderByDescending(a => a.EffectiveFrom)
            .ThenBy(a => a.OfficialName)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<BACAppointment>> GetByCommitteeIdAsync(Guid committeeId, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACAppointment>()
            .Include(a => a.Committee)
            .Include(a => a.ProjectAssignments.Where(pa => !pa.IsDeleted))
            .Where(a => a.BACCommitteeId == committeeId && !a.IsDeleted)
            .OrderByDescending(a => a.EffectiveFrom)
            .ThenBy(a => a.OfficialName)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<BACAppointment>> GetActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACAppointment>()
            .Include(a => a.Committee)
            .Include(a => a.ProjectAssignments.Where(pa => !pa.IsDeleted))
            .Where(a => a.UserId == userId && a.Status == BACAppointmentStatus.Active && !a.IsDeleted)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<BACAppointment>> GetHistoryChainAsync(Guid appointmentId, CancellationToken cancellationToken = default)
    {
        var all = await context.Set<BACAppointment>()
            .AsNoTracking()
            .Include(a => a.Committee)
            .Where(a => !a.IsDeleted)
            .ToListAsync(cancellationToken);

        var byId = all.ToDictionary(a => a.Id);
        if (!byId.TryGetValue(appointmentId, out var current))
            return [];

        // Walk backward to the root superseded appointment
        var visited = new HashSet<Guid> { current.Id };
        while (current.SupersedesAppointmentId.HasValue &&
               byId.TryGetValue(current.SupersedesAppointmentId.Value, out var prev) &&
               visited.Add(prev.Id))
        {
            current = prev;
        }

        // Walk forward collecting the entire supersession chain chronologically
        var chain = new List<BACAppointment>();
        var queue = new Queue<BACAppointment>();
        var collected = new HashSet<Guid> { current.Id };
        queue.Enqueue(current);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            chain.Add(node);
            foreach (var next in all.Where(a => a.SupersedesAppointmentId == node.Id))
            {
                if (collected.Add(next.Id))
                    queue.Enqueue(next);
            }
        }

        return chain.OrderBy(a => a.EffectiveFrom).ThenBy(a => a.CreatedAt).ToList();
    }
}

public class BACProjectAssignmentRepository : Repository<BACProjectAssignment>, IBACProjectAssignmentRepository
{
    private readonly ApplicationDbContext context;

    public BACProjectAssignmentRepository(ApplicationDbContext context, ISieveProcessor sieveProcessor)
        : base(context, sieveProcessor)
    {
        this.context = context;
    }
    public async Task<List<BACProjectAssignment>> GetByAppointmentIdAsync(Guid appointmentId, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACProjectAssignment>()
            .Include(pa => pa.ProcurementProject)
            .Where(pa => pa.BACAppointmentId == appointmentId && !pa.IsDeleted)
            .OrderByDescending(pa => pa.EffectiveFrom)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<BACProjectAssignment>> GetByProjectIdAsync(Guid procurementProjectId, CancellationToken cancellationToken = default)
    {
        return await context.Set<BACProjectAssignment>()
            .Include(pa => pa.Appointment)
                .ThenInclude(a => a.Committee)
            .Where(pa => pa.ProcurementProjectId == procurementProjectId && !pa.IsDeleted)
            .OrderByDescending(pa => pa.EffectiveFrom)
            .ToListAsync(cancellationToken);
    }
}

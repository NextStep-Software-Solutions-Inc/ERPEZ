using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ERPEZ.Domain.Entities.Procurement;

namespace ERPEZ.Domain.Interfaces;

public interface IBACCommitteeRepository : IRepository<BACCommittee>
{
    Task<List<BACCommittee>> GetAllWithAppointmentsAsync(bool activeOnly = false, CancellationToken cancellationToken = default);
}

public interface IBACAppointmentRepository : IRepository<BACAppointment>
{
    Task<BACAppointment?> GetWithDetailsAsync(Guid id, CancellationToken cancellationToken = default);
    Task<List<BACAppointment>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default);
    Task<List<BACAppointment>> GetByCommitteeIdAsync(Guid committeeId, CancellationToken cancellationToken = default);
    Task<List<BACAppointment>> GetActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<List<BACAppointment>> GetHistoryChainAsync(Guid appointmentId, CancellationToken cancellationToken = default);
}

public interface IBACProjectAssignmentRepository : IRepository<BACProjectAssignment>
{
    Task<List<BACProjectAssignment>> GetByAppointmentIdAsync(Guid appointmentId, CancellationToken cancellationToken = default);
    Task<List<BACProjectAssignment>> GetByProjectIdAsync(Guid procurementProjectId, CancellationToken cancellationToken = default);
}

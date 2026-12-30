using ERPEZ.Domain.Entities.Procurement;

namespace ERPEZ.Domain.Interfaces;

public interface IPublicSupplierApplicationRepository : IRepository<PublicSupplierApplication>
{
    Task<PublicSupplierApplication?> GetWithDocumentsByIdAsync(
        Guid id, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(Guid projectId, string tinNumber, CancellationToken cancellationToken);
    Task<bool> ExistsInRoundAsync(Guid biddingRoundId, string tinNumber, CancellationToken cancellationToken = default);
    Task<bool> ExistsInRoundAsync(Guid tenantId, Guid biddingRoundId, string tinNumber, CancellationToken cancellationToken = default);
    Task<bool> ExistsWithoutRoundAsync(Guid tenantId, Guid projectId, string tinNumber, CancellationToken cancellationToken = default);
}

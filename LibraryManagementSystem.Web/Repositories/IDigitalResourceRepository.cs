using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IDigitalResourceRepository
{
    Task<DigitalResource?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DigitalResource>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default);

    Task<DigitalResource> CreateAsync(DigitalResource resource, CancellationToken cancellationToken = default);

    Task<bool> UpdateAsync(DigitalResource resource, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

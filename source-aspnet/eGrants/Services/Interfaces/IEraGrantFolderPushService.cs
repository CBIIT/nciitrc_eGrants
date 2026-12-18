using eGrants.Models;

namespace eGrants.Services.Interfaces
{
    public interface IEraGrantFolderPushService
    {
        Task QueueDocumentAsync(EraGrantFolderQueueRequest request, CancellationToken cancellationToken = default);

        Task<int> ProcessPendingAsync(CancellationToken cancellationToken = default);

        Task<int> ProcessDocumentAsync(int documentId, CancellationToken cancellationToken = default);
    }
}

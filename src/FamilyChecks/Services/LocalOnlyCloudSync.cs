using FamilyChecks.Core;

namespace FamilyChecks.Services;

internal sealed class LocalOnlyCloudSync : ICloudSync
{
    private static Exception Unsupported() => new NotSupportedException("Семейная синхронизация пока доступна только на Android.");
    public Task<long> UploadAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken) => throw Unsupported();
    public Task<IReadOnlyList<RemoteChange>> ReadChangesAsync(SyncIdentity identity, long after, CancellationToken cancellationToken) => throw Unsupported();
    public Task AcknowledgeAsync(SyncIdentity identity, InboxRow inbox, CancellationToken cancellationToken) => throw Unsupported();
    public Task<bool> IsAcknowledgedAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken) => throw Unsupported();
    public Task<bool> NotifyAsync(SyncIdentity identity, string eventId, CancellationToken cancellationToken) => throw Unsupported();
}

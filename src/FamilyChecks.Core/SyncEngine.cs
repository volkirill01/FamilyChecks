namespace FamilyChecks.Core;

/// <summary>One bounded reconciliation pass. Scheduling and foreground listeners are platform concerns.</summary>
public sealed class SyncEngine(LocalDatabase database, ICloudSync cloud)
{
    public async Task RunAsync(SyncIdentity identity, CancellationToken cancellationToken = default)
    {
        // Fetch first so initial merges preserve the family's already accepted history.
        await PullAsync(identity, cancellationToken);
        foreach (var operation in await database.OutboxAsync(identity.Scope))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation.Stage != UploadStage.Pending) continue;
            var sequence = await cloud.UploadAsync(identity, operation, cancellationToken);
            await database.MarkUploadedAsync(operation.LocalSequence, sequence);
        }
        await PullAsync(identity, cancellationToken);
        foreach (var inbox in await database.AcknowledgmentsAsync(identity.Scope))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await cloud.AcknowledgeAsync(identity, inbox, cancellationToken);
            await database.MarkAcknowledgedSentAsync(inbox.Key);
        }
        foreach (var operation in await database.OutboxAsync(identity.Scope))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operation.Stage != UploadStage.Uploaded) continue;
            if (await cloud.IsAcknowledgedAsync(identity, operation, cancellationToken))
                await database.MarkAcknowledgedAsync(operation.LocalSequence);
            else if (!operation.NotificationAccepted && operation.NextNotificationAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                try
                {
                    var accepted = await cloud.NotifyAsync(identity, operation.Id, cancellationToken);
                    await database.NotificationResultAsync(operation, accepted, accepted ? "" : "Уведомление пока не отправлено.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    await database.NotificationResultAsync(operation, false, "Не удалось отправить уведомление.");
                }
            }
        }
        await database.CompleteAsync(identity.Scope);
    }

    private async Task PullAsync(SyncIdentity identity, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = await database.StateAsync(identity.Scope);
            var changes = await cloud.ReadChangesAsync(identity, state.Sequence, cancellationToken);
            if (changes.Count == 0) return;
            foreach (var change in changes.OrderBy(c => c.Sequence))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await database.ApplyAsync(identity.Scope, identity.Uid, change);
            }
        }
    }
}

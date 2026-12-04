using Android.Content;
using Android.Runtime;
using AndroidX.Work;
using FamilyChecks.Core;

namespace FamilyChecks.Services;

internal static class SyncWorkScheduler
{
    public static void Schedule()
    {
        var constraints = new Constraints.Builder().SetRequiredNetworkType(NetworkType.Connected!).Build();
        var request = new OneTimeWorkRequest.Builder(Java.Lang.Class.FromType(typeof(ProductSyncWorker)))
            .SetConstraints(constraints)
            .SetBackoffCriteria(BackoffPolicy.Exponential!, 30, Java.Util.Concurrent.TimeUnit.Seconds!)
            .Build();
        WorkManager.GetInstance(Android.App.Application.Context).EnqueueUniqueWork("product-sync", ExistingWorkPolicy.Keep!, request);
    }
}

[Register("com/orgos/familyreceipts/ProductSyncWorker")]
public sealed class ProductSyncWorker(Context context, WorkerParameters parameters) : Worker(context, parameters)
{
    public override Result DoWork()
    {
        try
        {
            var runtime = AppServices.Get<SyncRuntime>();
            runtime.RefreshSessionAsync().GetAwaiter().GetResult();
            if (runtime.Identity is null) return Result.InvokeSuccess();
            PushNotifications.RegisterAsync(false).GetAwaiter().GetResult();
            var outstanding = AppServices.Get<LocalDatabase>().OutboxAsync(runtime.Scope).GetAwaiter().GetResult();
            var acknowledgments = AppServices.Get<LocalDatabase>().AcknowledgmentsAsync(runtime.Scope).GetAwaiter().GetResult();
            return outstanding.Count > 0 || acknowledgments.Count > 0 ? Result.InvokeRetry() : Result.InvokeSuccess();
        }
        catch (Exception) { return Result.InvokeRetry(); }
    }
}

using Android.App;
using Android.Content;
using Android.Gms.Extensions;
using AndroidX.Core.App;
using FamilyChecks.Core;
using Plugin.Firebase.CloudMessaging;
using Plugin.Firebase.Firestore;

namespace FamilyChecks.Services;

internal static class PushNotifications
{
    public const string ChannelId = "family_changes";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _initialized;
    public static bool HasPermission => NotificationManagerCompat.From(Android.App.Application.Context)?.AreNotificationsEnabled() == true;

    private static string InstallationId
    {
        get
        {
            var value = Preferences.Default.Get("installation-id", "");
            if (value.Length == 0) { value = Guid.NewGuid().ToString("N"); Preferences.Default.Set("installation-id", value); }
            return value;
        }
    }
    private static string DevicePath(SyncIdentity identity) => $"families/{identity.FamilyId}/devices/{identity.Uid}_{InstallationId}";

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var manager = (NotificationManager)Android.App.Application.Context.GetSystemService(Context.NotificationService)!;
            manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Изменения семейных данных", NotificationImportance.Default));
        }
        FirebaseCloudMessagingImplementation.ChannelId = ChannelId;
        CrossFirebaseCloudMessaging.Current.TokenChanged += async (_, _) => await RegisterAsync(false);
        CrossFirebaseCloudMessaging.Current.NotificationReceived += (_, _) => SyncWorkScheduler.Schedule();
        CrossFirebaseCloudMessaging.Current.NotificationTapped += (_, _) =>
        {
            AppServices.Get<SyncRuntime>().OpenProducts();
            _ = AppServices.Get<SyncRuntime>().RefreshSessionAsync();
        };
    }

    public static async Task RegisterAsync(bool requestPermission)
    {
        var runtime = AppServices.Get<SyncRuntime>();
        if (runtime.Identity is not { } identity) return;
        if (!await Gate.WaitAsync(0)) return;
        try
        {
            Initialize();
            if (requestPermission && OperatingSystem.IsAndroidVersionAtLeast(33) && !HasPermission &&
                !Preferences.Default.Get("notification-permission-requested", false))
            {
                Preferences.Default.Set("notification-permission-requested", true);
                await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<NotificationPermission>());
            }
            if (!HasPermission) return;
            Firebase.Messaging.FirebaseMessaging.Instance.AutoInitEnabled = true;
            var token = await CrossFirebaseCloudMessaging.Current.GetTokenAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (runtime.Identity != identity) return;
            await CrossFirebaseFirestore.Current.GetDocument(DevicePath(identity)).SetDataAsync(new Dictionary<object, object>
            {
                ["uid"] = identity.Uid, ["token"] = token, ["enabled"] = true,
                ["updatedAt"] = FieldValue.ServerTimestamp()
            }).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception) { /* A failed registration is retried on resume; product writes remain durable. */ }
        finally { Gate.Release(); }
    }

    public static async Task UnregisterAsync(SyncIdentity? identity)
    {
        try
        {
            Firebase.Messaging.FirebaseMessaging.Instance.AutoInitEnabled = false;
            if (identity is not null)
                await CrossFirebaseFirestore.Current.GetDocument(DevicePath(identity)).DeleteDocumentAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception) { /* Token deletion below also invalidates stale server registrations. */ }
        try { await DeleteNativeTokenAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception) { /* Auth/data isolation does not depend on notification transport availability. */ }
    }

    private static async Task DeleteNativeTokenAsync() => await Firebase.Messaging.FirebaseMessaging.Instance.DeleteToken();

    internal sealed class NotificationPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(33) ? [(Android.Manifest.Permission.PostNotifications, true)] : [];
    }
}

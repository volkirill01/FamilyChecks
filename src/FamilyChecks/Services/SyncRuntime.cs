using FamilyChecks.Core;
#if ANDROID
using Plugin.Firebase.Auth;
using Plugin.Firebase.Firestore;
#endif

namespace FamilyChecks.Services;

internal sealed class SyncRuntime(LocalDatabase database, SyncEngine engine)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource _session = new();
    private IDisposable? _headListener;
    private IDisposable? _ackListener;
    private bool _foreground;
    private bool _queued;
    private bool _productsRequested;
    public string Scope { get; private set; } = GuestScope;
    public SyncIdentity? Identity { get; private set; }
    public string Status { get; private set; } = "Данные хранятся на этом телефоне.";
    public bool IsBusy { get; private set; }
    public event EventHandler? Changed;
    public event EventHandler? OpenProductsRequested;

    private static string GuestScope
    {
        get
        {
            var id = Preferences.Default.Get("local-profile-id", "");
            if (id.Length == 0) { id = Guid.NewGuid().ToString("N"); Preferences.Default.Set("local-profile-id", id); }
            return "local:" + id;
        }
    }

    public async Task RefreshSessionAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _session.Cancel(); _session.Dispose(); _session = new CancellationTokenSource();
            StopListeners(); Identity = null;
            string? uid = null;
#if ANDROID
            uid = CrossFirebaseAuth.Current.CurrentUser?.Uid;
#endif
            if (uid is null)
            {
                Scope = GuestScope;
                Status = "Данные хранятся на этом телефоне.";
                return;
            }
            var accountScope = "user:" + uid;
            if (Scope.StartsWith("local:", StringComparison.Ordinal))
            {
                await database.MergeAsync(Scope, accountScope);
                // A later sign-out starts a separate local profile; it cannot expose this account's cache.
                Preferences.Default.Set("local-profile-id", Guid.NewGuid().ToString("N"));
            }
            var family = Preferences.Default.Get("family-for-" + uid, "");
            Scope = string.IsNullOrEmpty(family) ? accountScope : $"{accountScope}:family:{family}";
            Status = string.IsNullOrEmpty(family) ? "Семья не подключена. Данные доступны на этом телефоне." : "Есть сохранённое подключение к семье.";
#if ANDROID
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                family = await PairingService.GetFamilyAsync(uid).WaitAsync(timeout.Token) ?? "";
                Preferences.Default.Set("family-for-" + uid, family);
            }
            catch (Exception)
            {
                Status = "Нет связи с сервером. Используются сохранённые данные.";
            }
#endif
            if (!string.IsNullOrEmpty(family))
            {
                var familyScope = $"{accountScope}:family:{family}";
                await database.MergeAsync(accountScope, familyScope);
                Scope = familyScope;
                Identity = new SyncIdentity(Scope, uid, family);
                StartListeners();
            }
            else Scope = accountScope;
        }
        catch (Exception)
        {
            Status = "Не удалось открыть локальные данные. Проверьте свободное место на устройстве.";
        }
        finally { _gate.Release(); Changed?.Invoke(this, EventArgs.Empty); }
        await RequestSyncAsync();
    }

    public async Task RequestSyncAsync(bool retryNotifications = false)
    {
        _queued = true;
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            do
            {
                _queued = false;
                var identity = Identity;
                if (identity is null || Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return;
                IsBusy = true; Status = "Синхронизация…"; Changed?.Invoke(this, EventArgs.Empty);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                try
                {
                    if (retryNotifications) await database.RetryNotificationsAsync(identity.Scope);
                    retryNotifications = false;
                    await engine.RunAsync(identity, timeout.Token);
                    var pending = await database.OutboxAsync(identity.Scope);
                    Status = pending.Count == 0 ? "Все изменения синхронизированы." : $"Ожидают подтверждения: {pending.Count}.";
                }
                catch (OperationCanceledException) { Status = "Синхронизация будет продолжена позже."; }
                catch (Exception exception)
                {
#if ANDROID && DEBUG
                    // Type and call site only: provider messages can contain private resource addresses.
                    Android.Util.Log.Warn("FamilyChecksSync", exception.GetType().Name + ": " + exception.StackTrace);
#endif
                    Status = exception.Message.Contains("PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase)
                        ? "Сервер отклонил синхронизацию. Обновите правила доступа Firestore."
                        : "Не удалось завершить синхронизацию. Изменения сохранены на телефоне.";
                }
                finally { IsBusy = false; Changed?.Invoke(this, EventArgs.Empty); }
            } while (_queued && !_session.IsCancellationRequested);
        }
        finally { _gate.Release(); }
#if ANDROID
        SyncWorkScheduler.Schedule();
#endif
    }

    public async Task DataSavedAsync()
    {
        Changed?.Invoke(this, EventArgs.Empty);
#if ANDROID
        SyncWorkScheduler.Schedule();
#endif
        await RequestSyncAsync();
    }

    public async Task BeforeSignOutAsync()
    {
        _session.Cancel(); StopListeners();
        var previousIdentity = Identity;
        Identity = null;
#if ANDROID
        await PushNotifications.UnregisterAsync(previousIdentity);
#endif
        await _gate.WaitAsync();
        try { Identity = null; }
        finally { _gate.Release(); }
    }

    public void SetForeground(bool foreground)
    {
        _foreground = foreground;
        if (foreground) StartListeners(); else StopListeners();
    }

    public bool ConsumeProductsRequest() { var requested = _productsRequested; _productsRequested = false; return requested; }
    public void OpenProducts() => MainThread.BeginInvokeOnMainThread(() =>
    {
        _productsRequested = true;
        OpenProductsRequested?.Invoke(this, EventArgs.Empty);
    });

    private void StartListeners()
    {
#if ANDROID
        if (!_foreground || Identity is not { } identity || _headListener is not null) return;
        _headListener = CrossFirebaseFirestore.Current.GetDocument($"families/{identity.FamilyId}/sync/state")
            .AddSnapshotListener<CloudHead>(_ => QueueSync(), _ => SetListenerError());
        _ackListener = CrossFirebaseFirestore.Current.GetCollection($"families/{identity.FamilyId}/acknowledgments")
            .AddSnapshotListener<CloudHead>(_ => QueueSync(), _ => SetListenerError());
#endif
    }
    private void QueueSync() => MainThread.BeginInvokeOnMainThread(async () => await RequestSyncAsync());
    private void SetListenerError() { Status = "Нет связи с сервером. Изменения сохранены на телефоне."; Changed?.Invoke(this, EventArgs.Empty); }
    private void StopListeners() { _headListener?.Dispose(); _headListener = null; _ackListener?.Dispose(); _ackListener = null; }
}

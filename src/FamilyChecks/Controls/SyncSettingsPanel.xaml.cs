using FamilyChecks.Core;
using FamilyChecks.Services;

namespace FamilyChecks.Controls;

public partial class SyncSettingsPanel : ContentView
{
    private readonly SyncRuntime _runtime = AppServices.Get<SyncRuntime>();
    private readonly LocalDatabase _database = AppServices.Get<LocalDatabase>();
    public SyncSettingsPanel()
    {
        InitializeComponent();
        Endpoint.Text = Preferences.Default.Get("notification-service-url", "");
        Loaded += async (_, _) => { _runtime.Changed += OnChanged; _database.Changed += OnChanged; await ReloadAsync(); };
        Unloaded += (_, _) => { _runtime.Changed -= OnChanged; _database.Changed -= OnChanged; };
    }
    private void OnChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(async () => await ReloadAsync());
    private async Task ReloadAsync()
    {
        Status.Text = _runtime.Status;
        SyncButton.IsEnabled = RetryButton.IsEnabled = !_runtime.IsBusy && _runtime.Identity is not null;
        PermissionButton.IsVisible = _runtime.Identity is not null;
        try
        {
            var operations = await _database.OutboxAsync(_runtime.Scope);
            Counts.Text = $"Ожидают отправки: {operations.Count(o => o.Stage == UploadStage.Pending)}. Ожидают подтверждения: {operations.Count(o => o.Stage == UploadStage.Uploaded)}.\nУведомления не отправлены: {operations.Count(o => o.Stage == UploadStage.Uploaded && !o.NotificationAccepted)}.";
            var state = await _database.StateAsync(_runtime.Scope);
            LastSync.Text = state.LastSuccessAt == 0 ? "Успешной синхронизации ещё не было." : "Последняя синхронизация: " + DateTimeOffset.FromUnixTimeSeconds(state.LastSuccessAt).ToLocalTime().ToString("g");
        }
        catch (Exception) { Counts.Text = "Не удалось прочитать состояние очереди."; }
    }
    private async void OnSyncClicked(object? sender, EventArgs e) => await _runtime.RefreshSessionAsync();
    private async void OnRetryClicked(object? sender, EventArgs e) => await _runtime.RequestSyncAsync(true);
    private async void OnPermissionClicked(object? sender, EventArgs e)
    {
#if ANDROID
        if (!PushNotifications.HasPermission && Preferences.Default.Get("notification-permission-requested", false))
        {
            AppInfo.ShowSettingsUI();
            return;
        }
        await PushNotifications.RegisterAsync(true);
        Message.Text = PushNotifications.HasPermission ? "Уведомления включены." : "Разрешите уведомления в настройках Android. Синхронизация данных остаётся доступной.";
        Message.Style = (Style)Application.Current!.Resources[PushNotifications.HasPermission ? "SuccessStatusLabelStyle" : "WarningStatusLabelStyle"];
        Message.IsVisible = true;
#endif
    }
    private async void OnSaveEndpointClicked(object? sender, EventArgs e)
    {
        var text = Endpoint.Text?.Trim() ?? "";
        if (text.Length != 0 && (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0))
        {
            Message.Text = "Введите корректный адрес HTTPS без параметров и данных входа.";
            Message.Style = (Style)Application.Current!.Resources["ErrorStatusLabelStyle"]; Message.IsVisible = true; return;
        }
        Preferences.Default.Set("notification-service-url", text.TrimEnd('/'));
        Message.Text = "Адрес сохранён на этом устройстве.";
        Message.Style = (Style)Application.Current!.Resources["SuccessStatusLabelStyle"]; Message.IsVisible = true;
        await _runtime.RequestSyncAsync(true);
    }
}

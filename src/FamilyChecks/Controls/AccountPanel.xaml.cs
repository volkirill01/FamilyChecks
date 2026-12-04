#if ANDROID
using Plugin.Firebase.Auth;
using Plugin.Firebase.Core.Exceptions;
#endif

namespace FamilyChecks.Controls;

public partial class AccountPanel : ContentView
{
    private bool _isCreatingAccount;
    private bool _isBusy;

    public AccountPanel()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    public bool IsWelcome { get; set; }
    public bool IsBusy => _isBusy;
    public event EventHandler? AuthenticationCompleted;
    public event EventHandler? BusyChanged;

    public async Task RefreshAsync()
    {
        if (IsWelcome)
            return;

#if ANDROID
        var user = CrossFirebaseAuth.Current.CurrentUser;
        ShowSignedInUser(user?.Email);
        if (user is not null)
            await RefreshPairingStateAsync(user.Uid);
#else
        SetStatus("Вход через Firebase пока доступен только в Android-приложении.");
#endif
    }

    private void OnModeButtonClicked(object? sender, EventArgs e)
    {
        _isCreatingAccount = !_isCreatingAccount;
        ConfirmPasswordEntry.IsVisible = _isCreatingAccount;
        SubmitButton.Text = _isCreatingAccount ? "Создать аккаунт" : "Войти";
        ModeButton.Text = _isCreatingAccount ? "У меня уже есть аккаунт" : "Создать аккаунт";
        ClearStatus();
    }

    private async void OnSubmitClicked(object? sender, EventArgs e)
    {
        if (_isBusy)
            return;

        var email = EmailEntry.Text?.Trim();
        var password = PasswordEntry.Text;

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            SetStatus("Введите адрес электронной почты и пароль.");
            return;
        }

        if (_isCreatingAccount)
        {
            if (password.Length < 6)
            {
                SetStatus("Пароль должен содержать не менее 6 символов.");
                return;
            }

            if (password != ConfirmPasswordEntry.Text)
            {
                SetStatus("Пароли не совпадают.");
                return;
            }
        }

        SetBusy(true);
        ClearStatus();

        try
        {
#if ANDROID
            var auth = CrossFirebaseAuth.Current;
            var user = _isCreatingAccount
                ? await auth.CreateUserAsync(email, password)
                : await auth.SignInWithEmailAndPasswordAsync(email, password);

            EntryPreference.UseAccount();
            _ = Services.AppServices.Get<Services.SyncRuntime>().RefreshSessionAsync();
            PasswordEntry.Text = string.Empty;
            ConfirmPasswordEntry.Text = string.Empty;
            if (IsWelcome)
                AuthenticationCompleted?.Invoke(this, EventArgs.Empty);
            else
            {
                ShowSignedInUser(user.Email ?? email);
                await RefreshPairingStateAsync(user.Uid);
            }
#else
            SetStatus("Вход через Firebase пока доступен только в Android-приложении.");
#endif
        }
        catch (Exception ex)
        {
            SetStatus(GetAuthErrorMessage(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnSignOutClicked(object? sender, EventArgs e)
    {
        if (_isBusy)
            return;

        SetBusy(true);
        try
        {
#if ANDROID
            await Services.AppServices.Get<Services.SyncRuntime>().BeforeSignOutAsync();
            await CrossFirebaseAuth.Current.SignOutAsync();
            EntryPreference.UseLocal();
            await Services.AppServices.Get<Services.SyncRuntime>().RefreshSessionAsync();
            ShowSignedInUser(null);
            PasswordEntry.Text = string.Empty;
            ConfirmPasswordEntry.Text = string.Empty;
#endif
        }
        catch (Exception ex)
        {
            SetStatus(GetAuthErrorMessage(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowSignedInUser(string? email)
    {
        var isSignedIn = !string.IsNullOrWhiteSpace(email);
        AccountDescriptionLabel.IsVisible = !isSignedIn;
        AuthPanel.IsVisible = !isSignedIn;
        SignedInPanel.IsVisible = isSignedIn;
        SignedInEmailLabel.Text = email ?? string.Empty;
        if (!isSignedIn)
        {
            PairingStatusLabel.Text = "";
            UnpairedPanel.IsVisible = false;
            InviteCodePanel.IsVisible = false;
            InviteCodeLabel.Text = "";
            InviteCodeEntry.Text = "";
        }
        ClearStatus();
    }

    private async Task RefreshPairingStateAsync(string uid)
    {
#if ANDROID
        SetPairingBusy(true);
        try
        {
            var family = await PairingService.GetFamilyAsync(uid);
            if (family is null)
            {
                PairingStatusLabel.Text = "Аккаунт ещё не подключён к семье.";
                UnpairedPanel.IsVisible = true;
                return;
            }

            PairingStatusLabel.Text = "Этот телефон подключён к семейному аккаунту.";
            UnpairedPanel.IsVisible = false;
            InviteCodePanel.IsVisible = false;
            ClearStatus();
        }
        catch (Exception ex)
        {
            PairingStatusLabel.Text = "Не удалось проверить подключение.";
            // Keep the invite controls visible so a transient status-read failure does not
            // make the account look as though it has no pairing actions available.
            UnpairedPanel.IsVisible = true;
            SetStatus(GetPairingErrorMessage(ex));
        }
        finally
        {
            SetPairingBusy(false);
        }
#else
        await Task.CompletedTask;
#endif
    }

    private async void OnCreateInviteClicked(object? sender, EventArgs e)
    {
#if ANDROID
        if (_isBusy)
            return;

        var user = CrossFirebaseAuth.Current.CurrentUser;
        if (user is null)
            return;

        SetPairingBusy(true);
        ClearStatus();
        try
        {
            var code = await PairingService.CreateInviteAsync(user.Uid);
            InviteCodeLabel.Text = code;
            InviteCodePanel.IsVisible = true;
            PairingStatusLabel.Text = "Код готов. Введите его на другом телефоне.";
        }
        catch (Exception ex)
        {
            SetStatus(GetPairingErrorMessage(ex));
        }
        finally
        {
            SetPairingBusy(false);
        }
#endif
    }

    private async void OnCopyInviteClicked(object? sender, EventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(InviteCodeLabel.Text))
        {
            await Clipboard.Default.SetTextAsync(InviteCodeLabel.Text);
            SetStatus("Код приглашения скопирован.", isSuccess: true);
        }
    }

    private async void OnJoinFamilyClicked(object? sender, EventArgs e)
    {
#if ANDROID
        if (_isBusy)
            return;

        var user = CrossFirebaseAuth.Current.CurrentUser;
        var code = InviteCodeEntry.Text?.Trim().ToUpperInvariant();
        if (user is null)
            return;
        if (string.IsNullOrWhiteSpace(code))
        {
            SetStatus("Введите код приглашения с другого телефона.");
            return;
        }

        SetPairingBusy(true);
        ClearStatus();
        try
        {
            await PairingService.JoinFamilyAsync(user.Uid, code);
            _ = Services.AppServices.Get<Services.SyncRuntime>().RefreshSessionAsync();
            InviteCodeEntry.Text = string.Empty;
            await RefreshPairingStateAsync(user.Uid);
            SetStatus("Аккаунты подключены друг к другу.", isSuccess: true);
        }
        catch (Exception ex)
        {
            SetStatus(GetPairingErrorMessage(ex));
        }
        finally
        {
            SetPairingBusy(false);
        }
#endif
    }

    private async void OnRefreshPairingClicked(object? sender, EventArgs e)
    {
#if ANDROID
        var user = CrossFirebaseAuth.Current.CurrentUser;
        if (user is not null)
            await RefreshPairingStateAsync(user.Uid);
#endif
    }

    private void SetPairingBusy(bool isBusy)
    {
        _isBusy = isBusy;
        CreateInviteButton.IsEnabled = !isBusy;
        JoinFamilyButton.IsEnabled = !isBusy;
        RefreshPairingButton.IsEnabled = !isBusy;
        InviteCodeEntry.IsEnabled = !isBusy;
        SubmitButton.IsEnabled = !isBusy;
        ModeButton.IsEnabled = !isBusy;
    }

    private static string GetPairingErrorMessage(Exception exception)
    {
        var message = exception.Message;
#if ANDROID
        if (exception is PairingOperationException operationException)
        {
            var detail = operationException.InnerException?.Message ?? operationException.Message;
            if (detail.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
                detail.Contains("PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase))
            {
                return $"Firestore отклонил запрос при {operationException.Operation}. Проверьте опубликованные правила Firestore для вашего проекта. Подробность: {detail}";
            }

            return $"Не удалось выполнить операцию при {operationException.Operation}. Подробность: {detail}";
        }
#endif

        if (message.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase))
        {
            return "Firestore отклонил запрос. В Firebase Console откройте Firestore Database → Rules и нажмите Publish для правил из файла firestore.rules в корне проекта. Затем перезапустите приложение.";
        }

        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("NOT_FOUND", StringComparison.OrdinalIgnoreCase))
        {
            return "Код приглашения не найден. Проверьте его и попробуйте ещё раз.";
        }

        if (exception is InvalidOperationException)
            return message;

        return "Не удалось выполнить операцию с приглашением. Проверьте подключение к интернету и попробуйте ещё раз.";
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        BusyChanged?.Invoke(this, EventArgs.Empty);
        SubmitButton.IsEnabled = !isBusy;
        ModeButton.IsEnabled = !isBusy;
        EmailEntry.IsEnabled = !isBusy;
        PasswordEntry.IsEnabled = !isBusy;
        ConfirmPasswordEntry.IsEnabled = !isBusy;
    }

    private void SetStatus(string message, bool isSuccess = false)
    {
        StatusLabel.Style = (Style)Application.Current!.Resources[
            isSuccess ? "SuccessStatusLabelStyle" : "ErrorStatusLabelStyle"];
        StatusLabel.Text = message;
        StatusLabel.IsVisible = true;
    }

    private void ClearStatus()
    {
        StatusLabel.Text = string.Empty;
        StatusLabel.IsVisible = false;
    }

    private static string GetAuthErrorMessage(Exception exception)
    {
#if ANDROID
        if (exception is CrossPlatformFirebaseAuthException authException)
        {
            var nativeMessage = authException.NativeErrorMessage ?? string.Empty;
            var lowerMessage = nativeMessage.ToLowerInvariant();

            if (lowerMessage.Contains("already in use"))
                return "Этот адрес электронной почты уже зарегистрирован.";
            if (lowerMessage.Contains("badly formatted") || lowerMessage.Contains("invalid email"))
                return "Проверьте правильность адреса электронной почты.";
            if (lowerMessage.Contains("no user record") || lowerMessage.Contains("user not found"))
                return "Аккаунт с таким адресом электронной почты не найден.";
            if (lowerMessage.Contains("invalid password") || lowerMessage.Contains("wrong password"))
                return "Неверный пароль.";
            if (lowerMessage.Contains("weak password") || lowerMessage.Contains("at least 6 characters"))
                return "Пароль должен содержать не менее 6 символов.";
            if (lowerMessage.Contains("network") || lowerMessage.Contains("timed out"))
                return "Нет связи с сервером. Проверьте подключение к интернету.";
            if (lowerMessage.Contains("too many requests"))
                return "Слишком много попыток. Подождите немного и попробуйте снова.";

            if (nativeMessage.Any(character => character is >= '\u0400' and <= '\u04FF'))
                return nativeMessage;

            return "Не удалось войти или создать аккаунт. Проверьте данные и подключение к интернету.";
        }
#endif

        return "Не удалось войти или создать аккаунт. Попробуйте ещё раз.";
    }
}

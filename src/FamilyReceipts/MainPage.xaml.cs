#if ANDROID
using Plugin.Firebase.Auth;
using Plugin.Firebase.Core.Exceptions;
#endif

namespace FamilyReceipts;

public partial class MainPage : ContentPage
{
    private bool _isCreatingAccount;
    private bool _isBusy;

    public MainPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

#if ANDROID
        ShowSignedInUser(CrossFirebaseAuth.Current.CurrentUser?.Email);
#else
        SetStatus("Firebase sign-in is currently configured for Android.");
#endif
    }

    private void OnModeButtonClicked(object? sender, EventArgs e)
    {
        _isCreatingAccount = !_isCreatingAccount;
        ConfirmPasswordEntry.IsVisible = _isCreatingAccount;
        SubmitButton.Text = _isCreatingAccount ? "Create account" : "Sign in";
        ModeButton.Text = _isCreatingAccount ? "I already have an account" : "Create a new account";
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
            SetStatus("Enter your email address and password.");
            return;
        }

        if (_isCreatingAccount)
        {
            if (password.Length < 6)
            {
                SetStatus("Use a password with at least 6 characters.");
                return;
            }

            if (password != ConfirmPasswordEntry.Text)
            {
                SetStatus("The passwords do not match.");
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

            ShowSignedInUser(user.Email ?? email);
#else
            SetStatus("Firebase sign-in is currently configured for Android.");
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
            await CrossFirebaseAuth.Current.SignOutAsync();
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
        AuthPanel.IsVisible = !isSignedIn;
        SignedInPanel.IsVisible = isSignedIn;
        SignedInEmailLabel.Text = email ?? string.Empty;
        ClearStatus();
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        SubmitButton.IsEnabled = !isBusy;
        ModeButton.IsEnabled = !isBusy;
        EmailEntry.IsEnabled = !isBusy;
        PasswordEntry.IsEnabled = !isBusy;
        ConfirmPasswordEntry.IsEnabled = !isBusy;
    }

    private void SetStatus(string message)
    {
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
            return authException.NativeErrorMessage ?? "Firebase sign-in failed. Check your connection and account details.";
#endif

        return exception.Message;
    }
}

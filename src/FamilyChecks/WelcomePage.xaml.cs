namespace FamilyChecks;

public partial class WelcomePage : ThemedContentPage
{
    private bool _isNavigating;

    public WelcomePage() => InitializeComponent();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Preserve entry for installations that already have a Firebase session.
        if (EntryPreference.HasChosenMode || EntryPreference.RestoreAccount())
            await OpenAppAsync();
    }

    private void OnSignInClicked(object? sender, EventArgs e)
    {
        SignInButton.IsVisible = false;
        Account.IsVisible = true;
    }

    private async void OnContinueClicked(object? sender, EventArgs e)
    {
        if (Account.IsBusy)
            return;
        EntryPreference.UseLocal();
        await OpenAppAsync();
    }

    private async void OnAuthenticationCompleted(object? sender, EventArgs e) => await OpenAppAsync();

    private void OnAccountBusyChanged(object? sender, EventArgs e) => ContinueButton.IsEnabled = !Account.IsBusy;

    private async Task OpenAppAsync()
    {
        if (_isNavigating)
            return;
        _isNavigating = true;
        try
        {
            // Absolute navigation removes welcome from Android's back stack.
            await Shell.Current.GoToAsync("//MainPage");
        }
        finally
        {
            _isNavigating = false;
        }
    }
}

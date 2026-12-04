using Microsoft.Extensions.DependencyInjection;

namespace FamilyChecks;

public partial class App : Application
{
	private const string ThemeModePreferenceKey = "theme-mode";
	public event EventHandler? ThemeModeChanged;

	public App()
	{
		InitializeComponent();
		// Default to the Android setting unless the user has selected an override.
		UserAppTheme = GetSavedThemeMode();
#if ANDROID
		// Also migrate preferences saved by earlier app versions.
		AndroidThemePreference.Apply(UserAppTheme);
		RequestedThemeChanged += (_, _) => Dispatcher.Dispatch(SystemBarTheme.Apply);
#endif
	}

	internal static AppTheme GetSavedThemeMode() =>
		Preferences.Default.Get(ThemeModePreferenceKey, "system") switch
		{
			"light" => AppTheme.Light,
			"dark" => AppTheme.Dark,
			_ => AppTheme.Unspecified
		};

	public void SetThemeMode(AppTheme theme)
	{
		var preference = theme switch
		{
			AppTheme.Unspecified => "system",
			AppTheme.Light => "light",
			AppTheme.Dark => "dark",
			_ => throw new ArgumentOutOfRangeException(nameof(theme))
		};
		Preferences.Default.Set(ThemeModePreferenceKey, preference);
		UserAppTheme = theme;
#if ANDROID
		AndroidThemePreference.Apply(theme);
#endif
		ThemeModeChanged?.Invoke(this, EventArgs.Empty);
#if ANDROID
		Dispatcher.Dispatch(SystemBarTheme.Apply);
#endif
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new AppShell());
		window.Stopped += (_, _) => Services.AppServices.Get<Services.SyncRuntime>().SetForeground(false);
		window.Resumed += async (_, _) =>
		{
			var runtime = Services.AppServices.Get<Services.SyncRuntime>();
			runtime.SetForeground(true);
			await runtime.RefreshSessionAsync();
#if ANDROID
			await Services.PushNotifications.RegisterAsync(false);
#endif
		};
		return window;
	}
}

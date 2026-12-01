using Android.App;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.View;

namespace FamilyReceipts;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    internal static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        // Apply saved resources before MAUI/AppCompat creates any native views.
        AndroidThemePreference.Apply(App.GetSavedThemeMode());
        WindowCompat.SetDecorFitsSystemWindows(Window!, false);
        base.OnCreate(savedInstanceState);
    }

    protected override void OnResume()
    {
        base.OnResume();
        SystemBarTheme.Apply();
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
            Current = null;
        base.OnDestroy();
    }
}

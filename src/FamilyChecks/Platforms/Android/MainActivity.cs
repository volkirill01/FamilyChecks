using Android.App;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.View;
using Android.Content;
using FamilyChecks.Services;
using Plugin.Firebase.CloudMessaging;

namespace FamilyChecks;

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
        SupportFragmentManager.RegisterFragmentLifecycleCallbacks(new SystemBarFragmentCallbacks(), true);
        PushNotifications.Initialize();
        if (Intent is not null)
        {
            FirebaseCloudMessagingImplementation.OnNewIntent(Intent);
            if (Intent.HasExtra("eventId")) AppServices.Get<SyncRuntime>().OpenProducts();
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent is not null) FirebaseCloudMessagingImplementation.OnNewIntent(intent);
        if (intent?.HasExtra("eventId") == true)
            AppServices.Get<SyncRuntime>().OpenProducts();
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

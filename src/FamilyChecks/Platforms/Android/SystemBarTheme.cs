using AndroidX.Core.View;
using Microsoft.Maui.Platform;

namespace FamilyChecks;

/// <summary>Uses the same XAML palette as the page template; contains no color literals.</summary>
internal static class SystemBarTheme
{
    public static void Apply()
    {
        var window = MainActivity.Current?.Window
            ?? Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Window;
        var application = Microsoft.Maui.Controls.Application.Current;
        if (window is null || application is null)
            return;

        var theme = application.UserAppTheme == AppTheme.Unspecified
            ? application.RequestedTheme
            : application.UserAppTheme;
        var isLight = theme != AppTheme.Dark;
        var surface = (Color)application.Resources[isLight ? "SurfaceLight" : "SurfaceDark"];
        var nativeSurface = surface.ToPlatform();
#if DEBUG
        Android.Util.Log.Debug("FamilyChecksTheme", $"Applying system bars: {theme}, surface {surface.ToHex()}");
#endif

        ApplyWindow(window, nativeSurface, isLight);
        if (MainActivity.Current is { } activity)
            ApplyModalWindows(activity.SupportFragmentManager, nativeSurface, isLight);
    }

    private static void ApplyModalWindows(AndroidX.Fragment.App.FragmentManager manager, Android.Graphics.Color surface, bool isLight)
    {
        foreach (var fragment in manager.Fragments)
        {
            if (fragment is AndroidX.Fragment.App.DialogFragment dialog && dialog.Dialog?.Window is { } window)
                ApplyWindow(window, surface, isLight);
            if (fragment.IsAdded) ApplyModalWindows(fragment.ChildFragmentManager, surface, isLight);
        }
    }

    private static void ApplyWindow(Android.Views.Window window, Android.Graphics.Color nativeSurface, bool isLight)
    {
        WindowCompat.SetDecorFitsSystemWindows(window, false);
        window.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(nativeSurface));
        window.DecorView.SetBackgroundColor(nativeSurface);
        ApplyAppBarSurface(window.DecorView, nativeSurface);

        // MAUI's compatibility window still uses native bar colors on some devices.
        // Under enforced edge-to-edge these are ignored; the matching safe-area
        // and window backgrounds supply the same surface color underneath.
#pragma warning disable CA1422 // Required for Android/MAUI compatibility windows.
        window.SetStatusBarColor(nativeSurface);
        window.SetNavigationBarColor(nativeSurface);
#pragma warning restore CA1422

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(35))
                window.StatusBarContrastEnforced = false;
            window.NavigationBarContrastEnforced = false;
        }

        var controller = new WindowInsetsControllerCompat(window, window.DecorView);
        controller.AppearanceLightStatusBars = isLight;
        controller.AppearanceLightNavigationBars = isLight;
    }

    private static void ApplyAppBarSurface(Android.Views.View view, Android.Graphics.Color surface)
    {
        // Shell's Material AppBarLayout draws the status-bar inset itself on
        // Android 15+. Its foreground otherwise keeps the native accent color.
        if (view is Google.Android.Material.AppBar.AppBarLayout appBar)
        {
            appBar.SetBackgroundColor(surface);
            appBar.SetStatusBarForegroundColor(surface);
        }

        if (view is Android.Views.ViewGroup group)
        {
            for (var index = 0; index < group.ChildCount; index++)
            {
                if (group.GetChildAt(index) is { } child)
                    ApplyAppBarSurface(child, surface);
            }
        }
    }
}

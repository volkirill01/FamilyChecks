using Android.App;
using Android.Content;
using AndroidX.AppCompat.App;

namespace FamilyReceipts;

internal static class AndroidThemePreference
{
    public static void Apply(AppTheme theme)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var manager = (UiModeManager?)Android.App.Application.Context.GetSystemService(Context.UiModeService);
            // Android persists this per-app override and uses it for the splash
            // before the process starts. Auto clears the override to follow system.
            manager?.SetApplicationNightMode((int)(theme switch
            {
                AppTheme.Light => UiNightMode.No,
                AppTheme.Dark => UiNightMode.Yes,
                _ => UiNightMode.Auto
            }));
        }
        else
        {
            AppCompatDelegate.DefaultNightMode = theme switch
            {
                AppTheme.Light => AppCompatDelegate.ModeNightNo,
                AppTheme.Dark => AppCompatDelegate.ModeNightYes,
                _ => AppCompatDelegate.ModeNightFollowSystem
            };
        }
    }
}

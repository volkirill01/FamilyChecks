namespace FamilyReceipts;

/// <summary>
/// Base for app pages: shared background, safe areas and Android system bar styling.
/// New XAML pages should use local:ThemedContentPage as their root element.
/// </summary>
public class ThemedContentPage : ContentPage
{
    public ThemedContentPage()
    {
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
        Shell.SetTitleView(this, new Controls.PageHeader { BindingContext = this });
        ControlTemplate = (ControlTemplate)Application.Current!.Resources["ThemedPageTemplate"];
        this.SetAppThemeColor(BackgroundColorProperty,
            (Color)Application.Current.Resources["SurfaceLight"],
            (Color)Application.Current.Resources["SurfaceDark"]);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        SystemBarTheme.Apply();
        // Shell finishes creating and styling its native app bar after Appearing.
        Dispatcher.Dispatch(SystemBarTheme.Apply);
#endif
    }
}

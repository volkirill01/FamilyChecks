#if ANDROID || IOS || MACCATALYST
using Microsoft.Maui.Platform;
#endif

namespace FamilyReceipts.Controls;

/// <summary>An SVG image button whose foreground follows the shared theme styles.</summary>
public class ThemeModeButton : ImageButton
{
    public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(
        nameof(IsSelected), typeof(bool), typeof(ThemeModeButton), false,
        propertyChanged: (bindable, _, selected) =>
        {
            ((ThemeModeButton)bindable).Style = (Style)Application.Current!.Resources[
                (bool)selected ? "SelectedThemeModeButtonStyle" : "ThemeModeButtonStyle"];
        });

    public static readonly BindableProperty IconColorProperty = BindableProperty.Create(
        nameof(IconColor), typeof(Color), typeof(ThemeModeButton), null,
        propertyChanged: (bindable, _, _) => ((ThemeModeButton)bindable).ApplyIconColor());

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public Color? IconColor
    {
        get => (Color?)GetValue(IconColorProperty);
        set => SetValue(IconColorProperty, value);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        ApplyIconColor();
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == SourceProperty.PropertyName)
            Dispatcher.Dispatch(ApplyIconColor);
    }

    private void ApplyIconColor()
    {
        if (IconColor is not { } color)
            return;
#if ANDROID
        if (Handler?.PlatformView is Android.Widget.ImageView image)
            AndroidX.Core.Widget.ImageViewCompat.SetImageTintList(image,
                Android.Content.Res.ColorStateList.ValueOf(color.ToPlatform()));
#elif IOS || MACCATALYST
        if (Handler?.PlatformView is UIKit.UIButton button)
        {
            button.SetImage(button.CurrentImage?.ImageWithRenderingMode(UIKit.UIImageRenderingMode.AlwaysTemplate),
                UIKit.UIControlState.Normal);
            button.TintColor = color.ToPlatform();
        }
#endif
    }
}

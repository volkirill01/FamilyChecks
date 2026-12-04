#if ANDROID || IOS || MACCATALYST
using Microsoft.Maui.Platform;
#endif

namespace FamilyChecks.Controls;

/// <summary>A decorative SVG/image with a theme-bound tint.</summary>
public sealed class ThemedImage : Image
{
    public static readonly BindableProperty IconColorProperty = BindableProperty.Create(
        nameof(IconColor), typeof(Color), typeof(ThemedImage), null,
        propertyChanged: (view, _, _) => ((ThemedImage)view).ApplyTint());
    public Color? IconColor { get => (Color?)GetValue(IconColorProperty); set => SetValue(IconColorProperty, value); }
    protected override void OnHandlerChanged() { base.OnHandlerChanged(); ApplyTint(); }
    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(Source)) Dispatcher.Dispatch(ApplyTint);
    }
    private void ApplyTint()
    {
        if (IconColor is not { } color) return;
#if ANDROID
        if (Handler?.PlatformView is Android.Widget.ImageView image)
            AndroidX.Core.Widget.ImageViewCompat.SetImageTintList(image, Android.Content.Res.ColorStateList.ValueOf(color.ToPlatform()));
#elif IOS || MACCATALYST
        if (Handler?.PlatformView is UIKit.UIImageView image)
        {
            image.Image = image.Image?.ImageWithRenderingMode(UIKit.UIImageRenderingMode.AlwaysTemplate);
            image.TintColor = color.ToPlatform();
        }
#endif
    }
}

using Microsoft.Maui.Controls.Shapes;

namespace FamilyChecks.Controls;

/// <summary>Shared tab surface, selection, palette and input for both orientations.</summary>
public sealed class SideTab : ContentView
{
    public const double TabWidth = 26;
    public const double PreferredHeight = 116;
    public const float TextTopInset = 22;
    public const float TextSize = 13;
    public const double CornerSize = 12;
    public const double HorizontalWidth = 116;

    private readonly Border _background;
    private readonly Button _button;
    private readonly string _paletteKey;
    private readonly string _title;
    private readonly bool _isFirst;
    private readonly bool _isLast;
    private readonly bool _horizontal;
    private readonly RoundRectangle _shape;
    private bool? _selected;

    public string TabId { get; }
    public event EventHandler? Selected;

    public SideTab(string id, string title, string paletteKey, bool isFirst = false, bool isLast = false, bool horizontal = false)
    {
        TabId = id;
        _paletteKey = paletteKey;
        _title = title; _isFirst = isFirst; _isLast = isLast; _horizontal = horizontal;
        WidthRequest = MinimumWidthRequest = MaximumWidthRequest = horizontal ? HorizontalWidth : TabWidth;
        if (horizontal) HeightRequest = MinimumHeightRequest = MaximumHeightRequest = TabWidth;
        Padding = 0;
        var resources = Application.Current!.Resources;
        View text;
        if (horizontal)
        {
            var label = new Label
            {
                Text = title, FontSize = TextSize, Margin = new Thickness(16, 0, 8, 0),
                VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation,
                InputTransparent = true
            };
            label.SetAppThemeColor(Label.TextColorProperty,
                (Color)resources["TextPrimaryLight"], (Color)resources["TextPrimaryDark"]);
            text = label;
        }
        else
        {
            var label = new VerticalTabTitle(title);
            label.SetAppThemeColor(VerticalTabTitle.TextColorProperty,
                (Color)resources["TextPrimaryLight"], (Color)resources["TextPrimaryDark"]);
            text = label;
        }
        // Keep native keyboard focus/accessibility while removing the native press effect.
        _button = new Button
        {
            BackgroundColor = (Color)Application.Current!.Resources["Transparent"],
            BorderWidth = 0,
            CornerRadius = 0,
            Padding = 0,
            MinimumWidthRequest = 0,
            MinimumHeightRequest = 0
        };
        _button.Clicked += (_, _) => Selected?.Invoke(this, EventArgs.Empty);
        _button.HandlerChanged += (_, _) => RemoveNativePressAnimation();
        _shape = new RoundRectangle();
        _background = new Border
        {
            StrokeThickness = 0,
            StrokeShape = _shape,
            Content = new Grid { Children = { _button, text } }
        };
        Content = _background;
        SetHeaderProgress(0);
        SetSelected(false);
    }

    internal void SetHeaderProgress(double progress)
    {
        var radius = _horizontal
            ? new CornerRadius(CornerSize, CornerSize, 0, 0)
            : new CornerRadius(_isFirst ? CornerSize * progress : CornerSize, 0, _isLast ? 0 : CornerSize, 0);
        if (_shape.CornerRadius != radius) _shape.CornerRadius = radius;
    }

    private void RemoveNativePressAnimation()
    {
#if ANDROID
        if (_button.Handler?.PlatformView is Android.Widget.Button button)
        {
            button.StateListAnimator = null;
            button.BackgroundTintList = null;
            button.Background = new Android.Graphics.Drawables.ColorDrawable(Android.Graphics.Color.Transparent);
        }
#endif
    }

    public void SetSelected(bool isSelected)
    {
        if (_selected == isSelected) return;
        _selected = isSelected;
        var resources = Application.Current!.Resources;
        var key = isSelected ? "Background" : _paletteKey;
        _background.SetAppThemeColor(BackgroundColorProperty,
            (Color)resources[$"{key}Light"], (Color)resources[$"{key}Dark"]);
        SemanticProperties.SetDescription(_button, $"{_title}{(isSelected ? ", выбрана" : "")}");
    }
}

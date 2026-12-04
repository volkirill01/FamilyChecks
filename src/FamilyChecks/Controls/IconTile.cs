namespace FamilyChecks.Controls;

/// <summary>One shared image-only icon cell for browsing and picking.</summary>
public sealed class IconTile : Border
{
    public const double PreferredSize = 72;
    public const double Spacing = 6;
    public static readonly BindableProperty FilenameProperty = BindableProperty.Create(
        nameof(Filename), typeof(string), typeof(IconTile), "",
        propertyChanged: (view, _, value) => ((IconTile)view)._preview.Filename = (string)value);
    private readonly IconPreview _preview = new()
    {
        WidthRequest = 36, HeightRequest = 36,
        HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center
    };
    public string Filename { get => (string)GetValue(FilenameProperty); set => SetValue(FilenameProperty, value); }
    public event EventHandler<TappedEventArgs>? Tapped;

    public IconTile()
    {
        HeightRequest = PreferredSize;
        Style = (Style)Application.Current!.Resources["IconTileStyle"];
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => Tapped?.Invoke(this, e);
        GestureRecognizers.Add(tap);
        Content = _preview;
    }

    public static double FitGrid(CollectionView view, GridItemsLayout layout)
    {
        if (view.Width <= 0) return PreferredSize;
        var columns = Math.Max(1, (int)((view.Width + Spacing) / (PreferredSize + Spacing)));
        if (layout.Span != columns) layout.Span = columns;
        return (view.Width - Spacing * (columns - 1)) / columns;
    }
}

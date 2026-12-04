using Microsoft.Maui.Controls.Shapes;

namespace FamilyChecks.Controls;

public sealed record HorizontalTab(string Id, string Title, string PaletteKey);

/// <summary>Retained navigation controls; transitions move/clip surfaces without resizing the body each frame.</summary>
public sealed class SideTabBar : ContentView
{
    private const double TabSpacing = 5;
    private const double HorizontalTopSpacing = 6;
    private const double HorizontalHeaderHeight = HorizontalTopSpacing + SideTab.TabWidth;
    private const uint TransitionMilliseconds = 240;
    private const string TransitionName = "HorizontalTabs";

    public static readonly BindableProperty SelectedTabProperty = BindableProperty.Create(
        nameof(SelectedTab), typeof(string), typeof(SideTabBar), "home", BindingMode.TwoWay,
        propertyChanged: (bindable, _, _) => ((SideTabBar)bindable).UpdateSelection());
    public static readonly BindableProperty HorizontalTabsProperty = BindableProperty.Create(
        nameof(HorizontalTabs), typeof(IReadOnlyList<HorizontalTab>), typeof(SideTabBar), Array.Empty<HorizontalTab>(),
        propertyChanged: (bindable, _, _) => ((SideTabBar)bindable).UpdateHorizontalTabs());
    public static readonly BindableProperty SelectedHorizontalTabProperty = BindableProperty.Create(
        nameof(SelectedHorizontalTab), typeof(string), typeof(SideTabBar), "", BindingMode.TwoWay,
        propertyChanged: (bindable, _, _) => ((SideTabBar)bindable).UpdateHorizontalSelection());
    public static readonly BindableProperty BodyProperty = BindableProperty.Create(
        nameof(Body), typeof(View), typeof(SideTabBar), null,
        propertyChanged: (bindable, _, value) => ((SideTabBar)bindable)._body.Content = (View?)value);

    private readonly AbsoluteLayout _layout = new() { IsClippedToBounds = true, Padding = 0 };
    private readonly Grid _rail;
    private readonly Grid _horizontalViewport;
    private readonly ScrollView _horizontalScroll;
    private readonly HorizontalStackLayout _horizontalStrip;
    private readonly RectangleGeometry _headerClip = new() { Rect = Rect.Zero };
    private readonly ContentView _body;
    private readonly BoxView _bodyBacking = new();
    private readonly List<SideTab> _tabs = [];
    private readonly List<SideTab> _horizontalTabs = [];
    private IReadOnlyList<HorizontalTab> _horizontalDefinitions = Array.Empty<HorizontalTab>();
    private double _headerProgress;
    private bool _hasHeader;

    public string SelectedTab { get => (string)GetValue(SelectedTabProperty); set => SetValue(SelectedTabProperty, value); }
    public IReadOnlyList<HorizontalTab> HorizontalTabs { get => (IReadOnlyList<HorizontalTab>)GetValue(HorizontalTabsProperty); set => SetValue(HorizontalTabsProperty, value); }
    public string SelectedHorizontalTab { get => (string)GetValue(SelectedHorizontalTabProperty); set => SetValue(SelectedHorizontalTabProperty, value); }
    public View? Body { get => (View?)GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public event EventHandler? SelectionChanged;
    public event EventHandler? HorizontalSelectionChanged;

    public SideTabBar()
    {
        Padding = 0;
        var resources = Application.Current!.Resources;
        _layout.SetAppThemeColor(BackgroundColorProperty, (Color)resources["TextPrimaryLight"], (Color)resources["TextPrimaryDark"]);
        _rail = new Grid { RowSpacing = TabSpacing, Padding = 0 };
        AddTab("home", "Главная", "HomeTab", isFirst: true);
        AddTab("checks", "Чеки", "ChecksTab");
        AddTab("reports", "Отчёты", "ReportsTab");
        AddTab("products", "Продукты", "ProductsTab");
        _rail.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        AddTab("settings", "Настройки", "SettingsTab", isLast: true);
        _horizontalStrip = new HorizontalStackLayout { Spacing = TabSpacing, HeightRequest = SideTab.TabWidth };
        _horizontalScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never, HeightRequest = SideTab.TabWidth,
            VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, HorizontalTopSpacing, 0, 0),
            Content = _horizontalStrip
        };
        _horizontalViewport = new Grid
        {
            IsClippedToBounds = true, Clip = _headerClip, InputTransparent = true,
            Children = { _horizontalScroll }
        };
        _horizontalViewport.SetAppThemeColor(BackgroundColorProperty, (Color)resources["TextPrimaryLight"], (Color)resources["TextPrimaryDark"]);
        AutomationProperties.SetExcludedWithChildren(_horizontalViewport, true);
        _body = new ContentView { Padding = 0 };
        _body.SetAppThemeColor(BackgroundColorProperty, (Color)resources["BackgroundLight"], (Color)resources["BackgroundDark"]);
        _bodyBacking.SetAppThemeColor(BoxView.ColorProperty, (Color)resources["BackgroundLight"], (Color)resources["BackgroundDark"]);
        _bodyBacking.InputTransparent = true;
        _layout.Children.Add(_bodyBacking);
        _layout.Children.Add(_rail);
        _layout.Children.Add(_body);
        _layout.Children.Add(_horizontalViewport);
        Content = _layout;
        _layout.SizeChanged += (_, _) => UpdateLayoutBounds();
        _rail.SizeChanged += (_, _) => UpdateRowHeights();
        Unloaded += (_, _) =>
        {
            this.AbortAnimation(TransitionName);
            SetHeaderProgress(HorizontalTabs.Count > 0 ? 1 : 0);
        };
        UpdateSelection();
    }

    private void AddTab(string id, string title, string paletteKey, bool isFirst = false, bool isLast = false)
    {
        var tab = new SideTab(id, title, paletteKey, isFirst, isLast);
        tab.Selected += (_, _) => SelectedTab = tab.TabId;
        var row = _rail.RowDefinitions.Count;
        _rail.RowDefinitions.Add(new RowDefinition(new GridLength(SideTab.PreferredHeight)));
        _rail.Add(tab, 0, row);
        _tabs.Add(tab);
    }

    private static void SetBounds(View view, Rect bounds)
    {
        if (AbsoluteLayout.GetLayoutBounds(view) != bounds) AbsoluteLayout.SetLayoutBounds(view, bounds);
    }
    private void UpdateLayoutBounds()
    {
        var width = _layout.Width; var height = _layout.Height;
        if (width <= 0 || height <= 0) return;
        var header = _hasHeader ? HorizontalHeaderHeight : 0;
        var bodyWidth = Math.Max(0, width - SideTab.TabWidth);
        SetBounds(_bodyBacking, new Rect(SideTab.TabWidth, 0, bodyWidth, height));
        SetBounds(_rail, new Rect(0, header, SideTab.TabWidth, Math.Max(0, height - header)));
        SetBounds(_body, new Rect(SideTab.TabWidth, header, bodyWidth, Math.Max(0, height - header)));
        SetBounds(_horizontalViewport, new Rect(SideTab.TabWidth, 0, bodyWidth, HorizontalHeaderHeight));
        SetHeaderProgress(_headerProgress);
    }
    private void UpdateRowHeights()
    {
        if (_rail.Height <= 0) return;
        var tabHeight = Math.Clamp((_rail.Height - TabSpacing * _tabs.Count) / _tabs.Count, 44, SideTab.PreferredHeight);
        foreach (var row in _rail.RowDefinitions)
            if (!row.Height.IsStar && row.Height.Value != tabHeight) row.Height = new GridLength(tabHeight);
    }
    private void UpdateSelection()
    {
        foreach (var tab in _tabs) tab.SetSelected(tab.TabId == SelectedTab);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void UpdateHorizontalTabs()
    {
        this.AbortAnimation(TransitionName);
        var show = HorizontalTabs.Count > 0;
        if (show)
        {
            // Collapsing keeps the strip mounted; recreate only when its definitions actually change.
            if (!_horizontalDefinitions.SequenceEqual(HorizontalTabs))
            {
                _horizontalStrip.Children.Clear(); _horizontalTabs.Clear();
                foreach (var definition in HorizontalTabs)
                {
                    var tab = new SideTab(definition.Id, definition.Title, definition.PaletteKey, horizontal: true);
                    tab.Selected += (_, _) => SelectedHorizontalTab = tab.TabId;
                    _horizontalTabs.Add(tab); _horizontalStrip.Children.Add(tab);
                }
                _horizontalDefinitions = HorizontalTabs.ToArray();
            }
            if (!HorizontalTabs.Any(tab => tab.Id == SelectedHorizontalTab)) SelectedHorizontalTab = HorizontalTabs[0].Id;
            else UpdateHorizontalSelection();
        }
        _horizontalViewport.InputTransparent = !show;
        AutomationProperties.SetExcludedWithChildren(_horizontalViewport, !show);
        _hasHeader = show;
        // The final viewport is measured once. Animation below changes only transforms and clipping.
        UpdateLayoutBounds();
        var target = show ? 1d : 0d;
        if (!IsLoaded || Math.Abs(_headerProgress - target) < 0.001)
        {
            SetHeaderProgress(target);
            return;
        }
        new Animation(SetHeaderProgress, _headerProgress, target).Commit(this, TransitionName,
            rate: 16, length: TransitionMilliseconds, easing: Easing.CubicInOut,
            finished: (_, cancelled) => { if (!cancelled) SetHeaderProgress(target); });
    }
    private void SetHeaderProgress(double progress)
    {
        _headerProgress = progress;
        var offset = HorizontalHeaderHeight * (progress - (_hasHeader ? 1 : 0));
        if (_body.TranslationY != offset) _body.TranslationY = offset;
        if (_rail.TranslationY != offset) _rail.TranslationY = offset;
        // The bottom tab stays anchored while the star spacer absorbs the rail's movement.
        if (_tabs[^1].TranslationY != -offset) _tabs[^1].TranslationY = -offset;
        var slide = -HorizontalHeaderHeight * (1 - progress);
        if (_horizontalScroll.TranslationY != slide) _horizontalScroll.TranslationY = slide;
        var clip = new Rect(0, 0, Math.Max(0, _layout.Width - SideTab.TabWidth), HorizontalHeaderHeight * progress);
        if (_headerClip.Rect != clip) _headerClip.Rect = clip;
        var opacity = progress > 0 ? 1d : 0d;
        if (_horizontalViewport.Opacity != opacity) _horizontalViewport.Opacity = opacity;
        _tabs[0].SetHeaderProgress(progress);
    }
    private void UpdateHorizontalSelection()
    {
        foreach (var tab in _horizontalTabs) tab.SetSelected(tab.TabId == SelectedHorizontalTab);
        HorizontalSelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

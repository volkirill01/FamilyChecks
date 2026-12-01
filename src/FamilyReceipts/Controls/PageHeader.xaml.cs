namespace FamilyReceipts.Controls;

public partial class PageHeader : ContentView
{
    private App? _subscribedApp;

    public PageHeader()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateSelection();
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_subscribedApp is null && Application.Current is App app)
        {
            _subscribedApp = app;
            app.ThemeModeChanged += OnThemeModeChanged;
        }
        UpdateSelection();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (_subscribedApp is not null)
            _subscribedApp.ThemeModeChanged -= OnThemeModeChanged;
        _subscribedApp = null;
    }

    private void OnThemeModeChanged(object? sender, EventArgs e) => UpdateSelection();
    private void OnSystemThemeClicked(object? sender, EventArgs e) => SetTheme(AppTheme.Unspecified);
    private void OnLightThemeClicked(object? sender, EventArgs e) => SetTheme(AppTheme.Light);
    private void OnDarkThemeClicked(object? sender, EventArgs e) => SetTheme(AppTheme.Dark);

    private void SetTheme(AppTheme theme)
    {
        if (Application.Current is App app)
            app.SetThemeMode(theme);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var theme = Application.Current?.UserAppTheme ?? AppTheme.Unspecified;
        SetSelected(SystemThemeButton, theme == AppTheme.Unspecified, "Системная тема");
        SetSelected(LightThemeButton, theme == AppTheme.Light, "Светлая тема");
        SetSelected(DarkThemeButton, theme == AppTheme.Dark, "Тёмная тема");
    }

    private static void SetSelected(ThemeModeButton button, bool selected, string label)
    {
        button.IsSelected = selected;
        SemanticProperties.SetDescription(button, selected ? $"{label}, выбрана" : label);
    }
}

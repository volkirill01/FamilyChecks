using FamilyChecks.Core;
using FamilyChecks.Pages;
using FamilyChecks.Services;
using System.Collections.ObjectModel;
using Microsoft.Maui.Dispatching;

namespace FamilyChecks.Controls;

public partial class ProductsPanel : ContentView
{
    public static readonly BindableProperty IsActiveProperty = BindableProperty.Create(
        nameof(IsActive), typeof(bool), typeof(ProductsPanel), true,
        propertyChanged: (view, _, _) => ((ProductsPanel)view).OnActiveChanged());
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public static readonly BindableProperty IconTileSizeProperty = BindableProperty.Create(
        nameof(IconTileSize), typeof(double), typeof(ProductsPanel), 72d);
    public double IconTileSize { get => (double)GetValue(IconTileSizeProperty); private set => SetValue(IconTileSizeProperty, value); }
    public static readonly BindableProperty SelectedSectionProperty = BindableProperty.Create(
        nameof(SelectedSection), typeof(string), typeof(ProductsPanel), "products",
        propertyChanged: (view, _, value) => ((ProductsPanel)view).SetSection((string)value));
    public string SelectedSection
    {
        get => (string)GetValue(SelectedSectionProperty);
        set => SetValue(SelectedSectionProperty, value);
    }
    private readonly LocalDatabase _database = AppServices.Get<LocalDatabase>();
    private readonly SyncRuntime _runtime = AppServices.Get<SyncRuntime>();
    private bool _icons;
    private bool _opening;
    private readonly ObservableCollection<Product> _visibleProducts = [];
    private readonly ObservableCollection<IconDefinition> _visibleIcons = [];
    private readonly IDispatcherTimer _reloadTimer;
    private IReadOnlyList<Product> _products = [];
    private IReadOnlyList<IconDefinition> _iconDefinitions = [];
    private string _cacheScope = "";
    private bool _productsDirty = true, _iconsDirty = true;
    private bool _active, _loading, _loadAgain;
    private int _dataVersion;

    public ProductsPanel()
    {
        InitializeComponent();
        ProductsList.ItemsSource = _visibleProducts;
        IconsList.ItemsSource = _visibleIcons;
        _reloadTimer = Dispatcher.CreateTimer();
        _reloadTimer.Interval = TimeSpan.FromMilliseconds(80);
        _reloadTimer.IsRepeating = false;
        _reloadTimer.Tick += async (_, _) => await ReloadActiveAsync();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }
    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (_active) return;
        _active = true;
        _database.CatalogChanged += OnCatalogChanged;
        _runtime.Changed += OnSessionChanged;
        EnsureScope();
        await ReloadActiveAsync();
    }
    private void OnUnloaded(object? sender, EventArgs e)
    {
        _active = false;
        _database.CatalogChanged -= OnCatalogChanged;
        _runtime.Changed -= OnSessionChanged;
        _reloadTimer.Stop();
        _dataVersion++;
        // Catch changes that occur while this cached tab is detached.
        _productsDirty = _iconsDirty = true;
    }
    private async void OnActiveChanged()
    {
        if (!IsActive)
        {
            // Empty tabs use a taller body. Keep the hidden catalog's viewport and recycled rows stable.
            if (Height > 0) { HeightRequest = Height; VerticalOptions = LayoutOptions.Start; }
            _reloadTimer.Stop();
            await Search.DismissKeyboardAsync();
            return;
        }
        HeightRequest = -1;
        VerticalOptions = LayoutOptions.Fill;
        if (!_active) return;
        EnsureScope();
        ApplyFilter();
        await ReloadActiveAsync();
        ScrollBar.Refresh();
    }
    private bool EnsureScope()
    {
        if (_cacheScope == _runtime.Scope) return false;
        _cacheScope = _runtime.Scope;
        _dataVersion++;
        _products = []; _iconDefinitions = [];
        _productsDirty = _iconsDirty = true;
        _visibleProducts.Clear(); _visibleIcons.Clear();
        Status.IsVisible = false;
        return true;
    }
    private void OnSessionChanged(object? sender, EventArgs e)
    {
        // Progress, retries and acknowledgments do not change the displayed catalog.
        if (_cacheScope == _runtime.Scope) return;
        Dispatcher.Dispatch(async () => { if (_active && EnsureScope()) await ReloadActiveAsync(); });
    }
    private void OnCatalogChanged(object? sender, CatalogChangedEventArgs change)
    {
        if (change.Scope != _runtime.Scope) return;
        Dispatcher.Dispatch(() =>
        {
            if (!_active || change.Scope != _cacheScope) return;
            _dataVersion++;
            if (change.Kind is null or EntityKind.Product) _productsDirty = true;
            if (change.Kind is null or EntityKind.Icon) _iconsDirty = true;
            if ((_icons && _iconsDirty) || (!_icons && _productsDirty)) ScheduleReload();
        });
    }
    private void ScheduleReload()
    {
        if (_active && IsActive && !_reloadTimer.IsRunning) _reloadTimer.Start();
    }
    private async Task ReloadActiveAsync()
    {
        if (!_active || !IsActive) return;
        if (_loading) { _loadAgain = true; return; }
        _loading = true; _loadAgain = false;
        var version = _dataVersion;
        var scope = _cacheScope;
        var icons = _icons;
        try
        {
            if (icons && _iconsDirty)
            {
                var snapshot = await Task.Run(() => _database.IconsAsync(scope));
                if (!AcceptSnapshot(scope, version)) return;
                _iconDefinitions = snapshot; _iconsDirty = false;
            }
            else if (!icons && _productsDirty)
            {
                var snapshot = await Task.Run(() => _database.ProductsAsync(scope));
                if (!AcceptSnapshot(scope, version)) return;
                _products = snapshot; _productsDirty = false;
            }
            ApplyFilter();
            Status.IsVisible = false;
        }
        catch (Exception)
        {
            if (_active && scope == _cacheScope)
            { Status.Text = "Не удалось загрузить локальные данные."; Status.IsVisible = true; }
        }
        finally { _loading = false; if (_loadAgain) ScheduleReload(); }
    }
    private bool AcceptSnapshot(string scope, int version)
    {
        if (_active && scope == _cacheScope && version == _dataVersion) return true;
        _loadAgain = _active;
        return false;
    }
    private void ApplyFilter()
    {
        if (!_active || !IsActive) return;
        var query = Search.Text;
        if (_icons)
            CatalogListProjection.UpdateIcons(_visibleIcons, _iconDefinitions.Where(icon => IconCatalog.Matches(icon, query)).ToArray());
        else
            CatalogListProjection.UpdateProducts(_visibleProducts, _products.Where(product => IconCatalog.Matches(product, query)).ToArray());
    }
    private async void SetSection(string section)
    {
        var icons = section == "icons";
        _icons = icons; Search.Text = "";
        Search.Placeholder = "Введите название или тег";
        SemanticProperties.SetDescription(AddButton, icons ? "Импортировать иконку" : "Добавить продукт");
        ProductsList.IsVisible = !icons; IconsList.IsVisible = icons;
        ScrollBar.ScrollTarget = icons ? IconsList : ProductsList;
        ApplyFilter();
        await ReloadActiveAsync();
    }
    private void OnIconsSizeChanged(object? sender, EventArgs e)
    {
        IconTileSize = IconTile.FitGrid(IconsList, IconGridLayout);
    }
    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();
    private async void OnAddClicked(object? sender, EventArgs e) => await OpenAsync(_icons ? new IconImportPage() : new ProductEditorPage());
    private async void OnProductTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: Product product })
            await OpenAsync(new ProductEditorPage(product));
    }
    private async void OnIconTapped(object? sender, TappedEventArgs e)
    {
        if (sender is BindableObject { BindingContext: IconDefinition icon })
            await OpenAsync(new IconImportPage(icon));
    }
    private async Task OpenAsync(Page page)
    {
        if (_opening) return;
        _opening = true;
        try { await Shell.Current.Navigation.PushModalAsync(new NavigationPage(page)); }
        catch (Exception) { Status.Text = "Не удалось открыть форму. Попробуйте ещё раз."; Status.IsVisible = true; }
        finally { _opening = false; }
    }
}

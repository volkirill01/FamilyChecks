using FamilyChecks.Core;
using FamilyChecks.Services;
using FamilyChecks.Controls;
using System.Collections.ObjectModel;

namespace FamilyChecks.Pages;

public partial class IconPickerPage : ThemedContentPage
{
    public static readonly BindableProperty IconTileSizeProperty = BindableProperty.Create(
        nameof(IconTileSize), typeof(double), typeof(IconPickerPage), IconTile.PreferredSize);
    public double IconTileSize { get => (double)GetValue(IconTileSizeProperty); private set => SetValue(IconTileSizeProperty, value); }
    private readonly TaskCompletionSource<IconDefinition?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _scope;
    private IReadOnlyList<IconDefinition> _icons = [];
    private readonly ObservableCollection<IconDefinition> _visibleIcons = [];
    private bool _closing;
    private IconPickerPage(string scope) { InitializeComponent(); _scope = scope; Icons.ItemsSource = _visibleIcons; }
    public static async Task<IconDefinition?> PickAsync(string scope)
    {
        var page = new IconPickerPage(scope);
        await Shell.Current.Navigation.PushModalAsync(new NavigationPage(page));
        return await page._result.Task;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try { _icons = await Task.Run(() => AppServices.Get<LocalDatabase>().IconsAsync(_scope)); Filter(); }
        catch (Exception) { Status.Text = "Не удалось загрузить иконки."; Status.IsVisible = true; }
    }
    protected override void OnDisappearing() { base.OnDisappearing(); _result.TrySetResult(null); }
    private void OnSearchChanged(object? sender, TextChangedEventArgs e) { if (Icons is not null) Filter(); }
    private void Filter() => CatalogListProjection.UpdateIcons(_visibleIcons, _icons.Where(i => IconCatalog.Matches(i, Search.Text)).ToArray());
    private void OnGridSizeChanged(object? sender, EventArgs e) => IconTileSize = IconTile.FitGrid(Icons, IconGridLayout);
    private async void OnIconTapped(object? sender, TappedEventArgs e)
    {
        if (_closing || sender is not BindableObject { BindingContext: IconDefinition icon }) return;
        _closing = true; _result.TrySetResult(icon);
        await Shell.Current.Navigation.PopModalAsync();
    }
    private async void OnCancelClicked(object? sender, EventArgs e) { if (!_closing) { _closing = true; await Shell.Current.Navigation.PopModalAsync(); } }
}

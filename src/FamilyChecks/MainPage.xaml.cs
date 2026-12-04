using FamilyChecks.Controls;
using FamilyChecks.Services;

namespace FamilyChecks;

public partial class MainPage : ThemedContentPage
{
    private readonly Dictionary<string, View> _content = [];
    private static readonly IReadOnlyList<HorizontalTab> ProductTabs =
    [new("products", "Продукты", "ProductsTab"), new("icons", "Иконки", "IconsTab")];

    public MainPage()
    {
        InitializeComponent();
        ShowTab();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var runtime = AppServices.Get<SyncRuntime>();
        runtime.OpenProductsRequested -= OnOpenProducts;
        runtime.OpenProductsRequested += OnOpenProducts;
        if (runtime.ConsumeProductsRequest()) Tabs.SelectedTab = "products";
        runtime.SetForeground(true);
        await runtime.RefreshSessionAsync();
#if ANDROID
        await PushNotifications.RegisterAsync(true);
#endif
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        AppServices.Get<SyncRuntime>().OpenProductsRequested -= OnOpenProducts;
    }

    private void OnOpenProducts(object? sender, EventArgs e)
    {
        AppServices.Get<SyncRuntime>().ConsumeProductsRequest();
        Tabs.SelectedTab = "products";
    }

    private void OnTabChanged(object? sender, EventArgs e)
    {
        if (TabContent is not null)
            ShowTab();
    }

    private void ShowTab()
    {
        var id = Tabs.SelectedTab;
        if (!_content.TryGetValue(id, out var content))
        {
            content = id switch
            {
                "settings" => new ScrollView { Content = new VerticalStackLayout { Children = { new AccountPanel(), new SyncSettingsPanel() } } },
                "products" => new ProductsPanel { IsActive = false, Opacity = 0 },
                _ => new Grid()
            };
            _content.Add(id, content);
        }
        if (_content.TryGetValue("products", out var retained) && retained is ProductsPanel productsPanel)
        {
            if (!TabContent.Children.Contains(productsPanel)) TabContent.Children.Insert(0, productsPanel);
            var selected = id == "products";
            productsPanel.IsActive = selected;
            productsPanel.Opacity = selected ? 1 : 0;
            // InputTransparent makes MAUI recreate this panel's native container, including
            // every catalog row. Move the hidden panel beyond the clipped viewport instead.
            productsPanel.TranslationX = selected ? 0 : Math.Max(TabContent.Width, 2000);
            AutomationProperties.SetExcludedWithChildren(productsPanel, !selected);
        }
        // Only the catalog needs to stay attached. Settings keeps its normal load/unload lifecycle.
        var other = id == "products" ? null : content;
        if (!ReferenceEquals(OtherTabContent.Content, other)) OtherTabContent.Content = other;
        OtherTabContent.IsVisible = id != "products";
        Tabs.HorizontalTabs = id == "products" ? ProductTabs : Array.Empty<HorizontalTab>();
        if (content is ProductsPanel products) products.SelectedSection = Tabs.SelectedHorizontalTab;
    }

    private void OnHorizontalTabChanged(object? sender, EventArgs e)
    {
        if (_content.TryGetValue("products", out var content) && content is ProductsPanel products)
            products.SelectedSection = Tabs.SelectedHorizontalTab;
    }
}

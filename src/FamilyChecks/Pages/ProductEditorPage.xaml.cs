using FamilyChecks.Core;
using FamilyChecks.Services;

namespace FamilyChecks.Pages;

public partial class ProductEditorPage : ThemedContentPage
{
    private readonly string _scope;
    private Product _product;
    private bool _busy;
    private readonly bool _isNew;
    private readonly string _originalIcon;
    public ProductEditorPage(Product? product = null)
    {
        InitializeComponent();
        _scope = AppServices.Get<SyncRuntime>().Scope;
        _isNew = product is null;
        _product = product ?? new Product(Guid.NewGuid().ToString("N"), "", "square-list-svgrepo-com");
        _originalIcon = _product.Icon;
        Title = product is null ? "Новый продукт" : "Изменить продукт";
        NameEntry.Text = _product.Name; IdLabel.Text = "Идентификатор: " + _product.Id;
        TagsEntry.Text = string.Join(", ", _product.Tags);
        Preview.Filename = _product.Icon; DeleteButton.IsVisible = product is not null;
    }
    private async void OnPickIconClicked(object? sender, EventArgs e)
    {
        if (_busy) return;
        var icon = await IconPickerPage.PickAsync(_scope);
        if (icon is null) return;
        _product = _product with { Icon = icon.Filename }; Preview.Filename = icon.Filename;
    }
    private async void OnSaveClicked(object? sender, EventArgs e) => await SaveAsync(false);
    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (_busy) return;
        bool confirmed;
        SetBusy(true);
        try { confirmed = await AppDialog.ConfirmAsync("Удалить продукт?", "Удаление будет передано второму участнику семьи.", "Удалить", destructive: true); }
        finally { SetBusy(false); }
        if (confirmed) await SaveAsync(true);
    }
    private async Task SaveAsync(bool deleted)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (AppServices.Get<SyncRuntime>().Scope != _scope) throw new InvalidOperationException("Аккаунт изменился. Откройте форму заново.");
            var product = (_product with { Name = deleted ? _product.Name : NameEntry.Text ?? "",
                Tags = deleted ? _product.Tags : IconCatalog.ParseTags(TagsEntry.Text ?? ""), Deleted = deleted }).Validate();
            if (!deleted && (_isNew || product.Icon != _originalIcon) && !(await AppServices.Get<LocalDatabase>().IconsAsync(_scope)).Any(icon => icon.Filename == product.Icon))
                throw new InvalidOperationException("Выберите доступную иконку продукта.");
            await AppServices.Get<LocalDatabase>().SaveProductAsync(_scope, product);
            await Shell.Current.Navigation.PopModalAsync();
            _ = AppServices.Get<SyncRuntime>().DataSavedAsync();
        }
        catch (Exception exception) { Status.Text = exception is ArgumentException or InvalidOperationException ? exception.Message : "Не удалось сохранить продукт."; Status.IsVisible = true; }
        finally { SetBusy(false); }
    }
    private void SetBusy(bool busy) { _busy = busy; SaveButton.IsEnabled = DeleteButton.IsEnabled = PickButton.IsEnabled = CancelButton.IsEnabled = !busy; }
    private async void OnCancelClicked(object? sender, EventArgs e) { if (!_busy) await Shell.Current.Navigation.PopModalAsync(); }
}

using FamilyChecks.Core;
using FamilyChecks.Services;

namespace FamilyChecks.Pages;

public partial class IconImportPage : ThemedContentPage
{
    private readonly string _scope;
    private string? _svg;
    private string _filename = "";
    private bool _busy;
    private readonly IconDefinition? _original;
    private string? _originalSvg;
    public IconImportPage(IconDefinition? icon = null)
    {
        InitializeComponent(); _scope = AppServices.Get<SyncRuntime>().Scope; _original = icon;
        if (icon is not null)
        {
            Title = "Изменить иконку"; PickButton.Text = "Заменить SVG-файл"; SaveButton.Text = "Сохранить изменения";
            DeleteButton.IsVisible = true; _filename = icon.Filename; FilenameLabel.Text = _filename;
            FilenameLabel.IsVisible = true;
            TagsEntry.Text = string.Join(", ", icon.Tags);
        }
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_original is null || _originalSvg is not null) return;
        SetBusy(true);
        try
        {
            var preview = await AppServices.Get<IconStorage>().PreviewAsync(_scope, _filename, Foreground());
            _originalSvg = _svg = await Task.Run(() => AppServices.Get<LocalDatabase>().ReadIconSvgAsync(_scope, _filename));
            Preview.Source = ImageSource.FromFile(preview);
            Preview.IsVisible = true;
        }
        catch (Exception) { Status.Text = "Не удалось загрузить файл иконки. Повторите синхронизацию."; Status.IsVisible = true; }
        finally { SetBusy(false); }
    }
    private static string Foreground()
    {
        var app = Application.Current!;
        var theme = app.UserAppTheme == AppTheme.Unspecified ? app.RequestedTheme : app.UserAppTheme;
        return ((Color)app.Resources[theme == AppTheme.Dark ? "TextPrimaryDark" : "TextPrimaryLight"]).ToHex();
    }
    private async void OnPickClicked(object? sender, EventArgs e)
    {
        if (_busy) return;
        SetBusy(true); Status.IsVisible = false;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Выберите SVG-иконку",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.Android] = ["image/svg+xml", "text/xml", "application/xml", "application/octet-stream"],
                    [DevicePlatform.WinUI] = [".svg"], [DevicePlatform.iOS] = ["public.svg-image"], [DevicePlatform.MacCatalyst] = ["public.svg-image"]
                })
            });
            if (file is null) return;
            if (!file.FileName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Выберите файл с расширением .svg.");
            using var stream = await file.OpenReadAsync();
            var svg = await Task.Run(() => SvgValidation.ReadAsync(stream));
            var app = Application.Current!;
            var theme = app.UserAppTheme == AppTheme.Unspecified ? app.RequestedTheme : app.UserAppTheme;
            var color = (Color)app.Resources[theme == AppTheme.Dark ? "TextPrimaryDark" : "TextPrimaryLight"];
            var preview = await AppServices.Get<IconStorage>().RenderAsync(svg, color.ToHex());
            _svg = svg; if (_original is null) _filename = SvgValidation.NewFilename(file.FileName);
            FilenameLabel.Text = _filename; Preview.Source = ImageSource.FromFile(preview);
            FilenameLabel.IsVisible = Preview.IsVisible = true;
        }
        catch (Exception ex) { Status.Text = ex is InvalidDataException ? ex.Message : "Не удалось открыть файл. Попробуйте выбрать его ещё раз."; Status.IsVisible = true; }
        finally { SetBusy(false); }
    }
    private async void OnSaveClicked(object? sender, EventArgs e) => await SaveAsync(false);
    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        if (_busy || _original is null) return;
        bool confirmed;
        SetBusy(true);
        try { confirmed = await AppDialog.ConfirmAsync("Удалить иконку?", "Иконка исчезнет из списка выбора. В существующих продуктах она останется. Удаление будет передано семье.", "Удалить", destructive: true); }
        finally { SetBusy(false); }
        if (confirmed) await SaveAsync(true);
    }
    private async Task SaveAsync(bool deleted)
    {
        if (_busy || _svg is null) return;
        SetBusy(true);
        try
        {
            if (_scope != AppServices.Get<SyncRuntime>().Scope) throw new InvalidOperationException("Аккаунт изменился. Откройте импорт заново.");
            var icon = deleted && _original is not null ? _original with { Deleted = true } :
                new IconDefinition(_filename, IconCatalog.ParseTags(TagsEntry.Text ?? ""));
            await AppServices.Get<LocalDatabase>().SaveIconAsync(_scope, icon, deleted ? _originalSvg! : _svg, _original is not null);
            await Shell.Current.Navigation.PopModalAsync();
            _ = AppServices.Get<SyncRuntime>().DataSavedAsync();
        }
        catch (Exception ex) { Status.Text = ex is ArgumentException or InvalidOperationException or InvalidDataException ? ex.Message : "Не удалось сохранить иконку."; Status.IsVisible = true; }
        finally { SetBusy(false); }
    }
    private void SetBusy(bool busy) { _busy = busy; PickButton.IsEnabled = CancelButton.IsEnabled = !busy; SaveButton.IsEnabled = DeleteButton.IsEnabled = !busy && _svg is not null; }
    private async void OnCancelClicked(object? sender, EventArgs e) { if (!_busy) await Shell.Current.Navigation.PopModalAsync(); }
}

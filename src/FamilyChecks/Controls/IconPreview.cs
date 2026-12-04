using FamilyChecks.Services;
using FamilyChecks.Core;
using ImageLease = FamilyChecks.Core.AsyncResourceCache<FamilyChecks.Services.IconStorage.PreviewRequest, Microsoft.Maui.Graphics.IImage>.Lease;

namespace FamilyChecks.Controls;

/// <summary>Fixed-size canvas: thumbnail completion repaints without measuring the row again.</summary>
public sealed class IconPreview : GraphicsView, IDrawable
{
    public static readonly BindableProperty FilenameProperty = BindableProperty.Create(
        nameof(Filename), typeof(string), typeof(IconPreview), "",
        propertyChanged: (view, _, _) => ((IconPreview)view).Reload());
    private int _generation;
    private CancellationTokenSource? _loadCancellation;
    private Application? _application;
    private LocalDatabase? _database;
    private ImageLease? _preview;
    private (string Scope, string Filename, string Foreground)? _request;
    private Color _foreground = Colors.Gray;
    public string Filename { get => (string)GetValue(FilenameProperty); set => SetValue(FilenameProperty, value); }

    public IconPreview()
    {
        Drawable = this;
        HeightRequest = WidthRequest = 48;
        InputTransparent = true;
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            if (_application is not null) _application.RequestedThemeChanged -= OnThemeChanged;
            if (_application is App app) app.ThemeModeChanged -= OnAppThemeChanged;
            _application = null;
            if (_database is not null) _database.CatalogChanged -= OnCatalogChanged;
            _database = null;
            CancelLoad();
            _preview?.Dispose(); _preview = null; _request = null;
        };
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var size = Math.Min(dirtyRect.Width, dirtyRect.Height);
        if (size <= 0) return;
        if (_preview is { } preview)
        {
            var bounds = new RectF((dirtyRect.Width - size) / 2, (dirtyRect.Height - size) / 2, size, size);
#if ANDROID
            if (IconBitmapDrawing.Draw(canvas, preview.Value, bounds)) return;
#endif
            canvas.DrawImage(preview.Value, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            return;
        }
        // Draw the fallback in the same surface; no Label/Image visibility or font-size changes.
        var cx = dirtyRect.Center.X; var cy = dirtyRect.Center.Y; var radius = size * 0.25f;
        using var path = new PathF();
        path.MoveTo(cx, cy - radius); path.LineTo(cx + radius, cy);
        path.LineTo(cx, cy + radius); path.LineTo(cx - radius, cy); path.Close();
        canvas.Antialias = true;
        canvas.StrokeColor = _foreground;
        canvas.StrokeSize = Math.Max(1, size * 0.045f);
        canvas.DrawPath(path);
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_database is null)
        {
            _ = AppServices.Get<IconStorage>(); // Cache invalidation runs before visible cells refresh.
            _database = AppServices.Get<LocalDatabase>();
            _database.CatalogChanged += OnCatalogChanged;
        }
        if (_application is null)
        {
            _application = Application.Current;
            if (_application is not null) _application.RequestedThemeChanged += OnThemeChanged;
            if (_application is App app) app.ThemeModeChanged += OnAppThemeChanged;
        }
        Reload();
    }
    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => Reload();
    private void OnAppThemeChanged(object? sender, EventArgs e) => Reload();
    private void OnCatalogChanged(object? sender, CatalogChangedEventArgs change)
    {
        if (change.Kind == EntityKind.Product || change.Scope != AppServices.Get<SyncRuntime>().Scope ||
            (change.EntityId is not null && change.EntityId != Filename)) return;
        Dispatcher.Dispatch(() => { if (IsLoaded && change.Scope == AppServices.Get<SyncRuntime>().Scope) Reload(force: true); });
    }
    private void CancelLoad()
    {
        _generation++;
        _loadCancellation?.Cancel(); _loadCancellation?.Dispose(); _loadCancellation = null;
    }
    private async void Reload(bool force = false)
    {
        if (!IsLoaded || Handler is null) return;
        var app = Application.Current!;
        var theme = app.UserAppTheme == AppTheme.Unspecified ? app.RequestedTheme : app.UserAppTheme;
        _foreground = (Color)app.Resources[theme == AppTheme.Dark ? "TextPrimaryDark" : "TextPrimaryLight"];
        var request = (Scope: AppServices.Get<SyncRuntime>().Scope, Filename, Foreground: _foreground.ToHex());
        if (!force && _request == request) return; // System/app theme events can describe the same effective color.
        CancelLoad();
        _request = request;
        _preview?.Dispose(); _preview = null;
        Invalidate();
        if (string.IsNullOrWhiteSpace(Filename)) return;
        var generation = _generation;
        var cancellation = _loadCancellation = new CancellationTokenSource();
        ImageLease? ready = null;
        try
        {
            ready = await AppServices.Get<IconStorage>().AcquirePreviewAsync(request.Scope, request.Filename, request.Foreground, cancellation.Token);
            if (generation != _generation || !IsLoaded) return;
            _preview = ready; ready = null;
            Invalidate();
        }
        catch (OperationCanceledException) { /* Recycled cells only cancel their own wait. */ }
        catch (Exception) { if (generation == _generation) _request = null; /* Keep the fallback. */ }
        finally { ready?.Dispose(); }
    }
}

using FamilyChecks.Core;
using System.Collections.Concurrent;
using SkiaSharp;
using Svg.Skia;
using Microsoft.Maui.Graphics.Platform;
using PreviewImage = Microsoft.Maui.Graphics.IImage;

namespace FamilyChecks.Services;

/// <summary>Resolves extension-free names and keeps original SVGs and rendered thumbnails private.</summary>
internal sealed class IconStorage
{
    private readonly LocalDatabase _database;
    private readonly SemaphoreSlim _renderGate = new(2, 2);
    private const int DecodedThumbnailCacheCapacity = 96; // ~6 MiB of idle 128x128 RGBA images.
    private readonly AsyncResourceCache<PreviewRequest, PreviewImage> _decoded = new(DecodedThumbnailCacheCapacity);
    private readonly ConcurrentDictionary<(string Scope, string? Filename), long> _versions = new();
    private readonly Lazy<string> _bundledRevision = new(BundledRevision);
    private readonly ConcurrentDictionary<string, Lazy<Task<Dictionary<string, IconDefinition>>>> _metadata = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _previews = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _renders = new();

    public IconStorage(LocalDatabase database)
    {
        _database = database;
        database.CatalogChanged += (sender, change) =>
        {
            if (change.Kind is not (null or EntityKind.Icon)) return;
            _metadata.TryRemove(change.Scope, out _);
            _versions.AddOrUpdate((change.Scope, change.EntityId), 1, (_, version) => version + 1);
        };
    }

    public readonly record struct PreviewRequest(string Scope, string Filename, string Foreground, long ScopeVersion, long IconVersion);

    public Task<AsyncResourceCache<PreviewRequest, PreviewImage>.Lease> AcquirePreviewAsync(
        string scope, string filename, string foreground, CancellationToken cancellationToken)
    {
        _versions.TryGetValue((scope, null), out var scopeVersion);
        _versions.TryGetValue((scope, filename), out var iconVersion);
        var request = new PreviewRequest(scope, filename, foreground, scopeVersion, iconVersion);
        return _decoded.AcquireAsync(request, async () =>
        {
            var path = await PreviewCoreAsync(scope, filename, foreground).ConfigureAwait(false);
            using var stream = File.OpenRead(path);
            return PlatformImage.FromStream(stream) ?? throw new InvalidDataException("Не удалось загрузить иконку.");
        }, cancellationToken);
    }

    private static string BundledRevision()
    {
#if ANDROID
        var context = Android.App.Application.Context;
        return context.PackageManager!.GetPackageInfo(context.PackageName!, Android.Content.PM.PackageInfoFlags.MetaData)!.LastUpdateTime.ToString(System.Globalization.CultureInfo.InvariantCulture);
#else
        return AppInfo.Current.VersionString + AppInfo.Current.BuildString + typeof(IconStorage).Assembly.ManifestModule.ModuleVersionId;
#endif
    }

    // Even cache checks, SQLite deserialization and SVG validation run away from the UI thread.
    // Cancel only this cell's wait: another visible cell may share the same pending render.
    public Task<string> PreviewAsync(string scope, string filename, string foreground, CancellationToken cancellationToken = default) =>
        Task.Run(() => PreviewCoreAsync(scope, filename, foreground), cancellationToken).WaitAsync(cancellationToken);

    private async Task<string> PreviewCoreAsync(string scope, string filename, string foreground)
    {
        IconDefinition.ValidateFilename(filename);
        var metadata = _metadata.GetOrAdd(scope, value => new Lazy<Task<Dictionary<string, IconDefinition>>>(async () =>
            (await _database.IconsAsync(value, true).ConfigureAwait(false)).ToDictionary(icon => icon.Filename)));
        Dictionary<string, IconDefinition> icons;
        try { icons = await metadata.Value.ConfigureAwait(false); }
        catch { _metadata.TryRemove(new(scope, metadata)); throw; }
        if (!icons.TryGetValue(filename, out var icon)) throw new FileNotFoundException("Иконка пока не загружена.");
        var fileScope = icon.IsBundled ? IconFiles.BundledScope : scope;
        var revision = icon.IsBundled ? _bundledRevision.Value : icon.ContentHash;
        var key = $"v2|{fileScope}|{filename}|{revision}|{foreground}";
        var path = Path.Combine(FileSystem.CacheDirectory, $"icon-{SvgValidation.Hash(key)}.png");
        if (File.Exists(path)) return path;
        var pending = _previews.GetOrAdd(key, _ => new Lazy<Task<string>>(() => LoadPreviewAsync(scope, icon, foreground, path)));
        try { return await pending.Value.ConfigureAwait(false); }
        finally { _previews.TryRemove(new(key, pending)); }
    }

    private async Task<string> LoadPreviewAsync(string scope, IconDefinition icon, string foreground, string path)
    {
        var fileScope = icon.IsBundled ? IconFiles.BundledScope : scope;
        string svg;
        if (icon.IsBundled)
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync($"UserIcons/{icon.Filename}.svg").ConfigureAwait(false);
            svg = await SvgValidation.ReadAsync(stream).ConfigureAwait(false);
            await _database.Files.WriteAsync(fileScope, icon.Filename, svg).ConfigureAwait(false);
        }
        else svg = await _database.Files.ReadAsync(fileScope, icon.Filename, icon.ContentHash).ConfigureAwait(false);
        if (!icon.IsBundled && SvgValidation.Hash(svg) != icon.ContentHash) throw new InvalidDataException("Файл иконки повреждён.");
        return await RenderFileAsync(svg, foreground, path).ConfigureAwait(false);
    }

    public Task<string> RenderAsync(string svg, string foreground) => Task.Run(async () =>
    {
        var filename = Path.Combine(FileSystem.CacheDirectory, $"icon-{SvgValidation.Hash(svg + foreground)}.png");
        if (File.Exists(filename)) return filename;
        var pending = _renders.GetOrAdd(filename, _ => new Lazy<Task<string>>(() => RenderFileAsync(svg, foreground, filename)));
        try { return await pending.Value.ConfigureAwait(false); }
        finally { _renders.TryRemove(new(filename, pending)); }
    });

    private async Task<string> RenderFileAsync(string svg, string foreground, string filename)
    {
        await _renderGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(filename)) return filename;
            SvgValidation.Validate(svg);
                // Keep colored artwork, but make monochrome black paths visible in both themes.
                var themed = System.Text.RegularExpressions.Regex.Replace(svg,
                    "(?i)(stroke|fill)=(['\"])(?:#000000|#000|black)\\2", $"$1=\"{foreground}\"");
                using var parsed = new SKSvg();
                parsed.FromSvg(themed);
                var picture = parsed.Picture ?? throw new InvalidDataException("Не удалось отобразить SVG.");
                var bounds = picture.CullRect;
                if (!float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0)
                    throw new InvalidDataException("SVG должен иметь корректный размер или viewBox.");
                using var surface = SKSurface.Create(new SKImageInfo(128, 128));
                surface.Canvas.Clear(SKColors.Transparent);
                var scale = 112 / Math.Max(bounds.Width, bounds.Height);
                surface.Canvas.Translate((128 - bounds.Width * scale) / 2, (128 - bounds.Height * scale) / 2);
                surface.Canvas.Scale(scale);
                surface.Canvas.Translate(-bounds.Left, -bounds.Top);
                surface.Canvas.DrawPicture(picture);
                using var image = surface.Snapshot();
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                var temporary = filename + ".tmp";
                using (var output = File.Create(temporary)) data.SaveTo(output);
                File.Move(temporary, filename, true);
            return filename;
        }
        finally { _renderGate.Release(); }
    }
}

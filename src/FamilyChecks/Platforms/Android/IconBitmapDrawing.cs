using Android.Graphics;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Graphics.Platform;
using GraphicsImage = Microsoft.Maui.Graphics.IImage;
using GraphicsRect = Microsoft.Maui.Graphics.RectF;

namespace FamilyChecks.Controls;

/// <summary>Filtered Android bitmap drawing; used only by the UI-thread canvas callbacks.</summary>
internal static class IconBitmapDrawing
{
    private static readonly Android.Graphics.Paint ImagePaint = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    private static readonly Android.Graphics.RectF Destination = new();

    public static bool Draw(ICanvas canvas, GraphicsImage image, GraphicsRect bounds)
    {
        var platform = (canvas as ScalingCanvas)?.ParentCanvas as PlatformCanvas ?? canvas as PlatformCanvas;
        if (platform?.Canvas is not { } native || image is not PlatformImage { PlatformRepresentation: { } bitmap }) return false;
        // GraphicsView uses a ScalingCanvas for density. DrawImage in MAUI 10 passes a null,
        // unfiltered paint for opaque images, causing jagged edges when a PNG is scaled.
        var density = canvas.DisplayScale;
        Destination.Set(bounds.Left * density, bounds.Top * density, bounds.Right * density, bounds.Bottom * density);
        native.DrawBitmap(bitmap, null, Destination, ImagePaint);
        return true;
    }
}

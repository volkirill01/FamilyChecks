namespace FamilyChecks.Controls;

/// <summary>Draws a vertical title without rotating a native label's layout bounds.</summary>
internal sealed class VerticalTabTitle : GraphicsView, IDrawable
{
    public static readonly BindableProperty TextColorProperty = BindableProperty.Create(
        nameof(TextColor), typeof(Color), typeof(VerticalTabTitle), default(Color),
        propertyChanged: (view, _, _) => ((VerticalTabTitle)view).Invalidate());

    public Color TextColor
    {
        get => (Color)GetValue(TextColorProperty);
        set => SetValue(TextColorProperty, value);
    }

    public string Text { get; }

    public VerticalTabTitle(string text)
    {
        Text = text;
        Drawable = this;
        InputTransparent = true;
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.SaveState();
        const float topInset = SideTab.TextTopInset;
        canvas.Translate(dirtyRect.Width / 2, topInset);
        canvas.Rotate(-90);
        canvas.FontSize = SideTab.TextSize;
        canvas.FontColor = TextColor;
        var textSpace = Math.Max(0, dirtyRect.Height - topInset);
        canvas.DrawString(Text, -textSpace, -dirtyRect.Width / 2,
            textSpace, dirtyRect.Width, HorizontalAlignment.Right, VerticalAlignment.Center);
        canvas.RestoreState();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

public sealed class DustProgressIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<DustProgressIcon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<DustProgressIcon, double>(nameof(Progress));
    private static readonly IBrush FillBrush = new SolidColorBrush(Color.Parse("#43D794"));
    private static readonly IPen OutlinePen = new Pen(Brushes.White, 1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    static DustProgressIcon() => AffectsRender<DustProgressIcon>(DataProperty, ProgressProperty);

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } brush) return;
        double progress = Math.Clamp(Progress / 100, 0, 1);
        if (progress > 0)
        {
            Rect shape = brush.Bounds;
            double fill = shape.Height * progress;
            using (context.PushClip(new Rect(0, shape.Bottom - fill, Bounds.Width, fill)))
                context.DrawGeometry(FillBrush, null, brush);
        }
        context.DrawGeometry(null, OutlinePen, brush);
    }
}

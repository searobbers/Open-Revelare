using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OpenRevelare.Gui.Controls;

internal sealed class RollCanisterPreview : Control
{
    internal const double ArtworkWidth = 138;
    internal const double ArtworkHeight = 256;
    private static readonly IBrush White = new SolidColorBrush(Color.Parse("#F0F0EF"));
    private static readonly Pen Rim = new(new SolidColorBrush(Color.Parse("#595C5A")), 0.6);
    private static readonly IBrush BlackMetal = Gradient(false, "#111213", "#424445", "#09090A", "#2F3031", "#111213");
    private static readonly IBrush SilverMetal = Gradient(false, "#4F5557", "#B4B6B7", "#303638", "#929697", "#44484A");
    private static readonly IBrush CapShade = Gradient(true, "#45FFFFFF", "#00000000", "#59000000");
    private static readonly IBrush LabelShade = Gradient(false, "#66000000", "#00000000", "#19FFFFFF", "#00000000", "#75000000");

    internal string Film { get; set; } = "";
    internal string Date { get; set; } = "";
    internal string Process { get; set; } = "";
    internal int Count { get; set; }
    internal bool MediumFormat { get; set; }
    internal bool Silver { get; set; }
    internal Color Accent { get; set; }
    internal Bitmap? Artwork { get; set; }
    internal Bitmap? LibraryArtwork { get; set; }
    internal double ArtworkAspect => LibraryArtwork is { } bitmap
        ? bitmap.Size.Width / bitmap.Size.Height : ArtworkWidth / ArtworkHeight;

    public override void Render(DrawingContext context) => Draw(context, new Rect(Bounds.Size));

    internal Rect ArtworkBounds(Rect bounds)
    {
        double height = Math.Min(bounds.Width / ArtworkAspect, bounds.Height);
        var size = new Size(height * ArtworkAspect, height);
        return new Rect(bounds.Center.X - size.Width / 2, bounds.Center.Y - size.Height / 2, size.Width, size.Height);
    }

    internal void Draw(DrawingContext context, Rect bounds)
    {
        Rect artworkBounds = ArtworkBounds(bounds);
        if (LibraryArtwork is { } libraryArtwork)
        {
            context.DrawImage(libraryArtwork, artworkBounds);
            return;
        }
        double scale = artworkBounds.Width / ArtworkWidth;
        if (scale <= 0) return;
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(artworkBounds.X, artworkBounds.Y));
        IBrush metal = Silver ? SilverMetal : BlackMetal;
        if (!MediumFormat) Metal(new Rect(40, 1, 58, 33), 3);

        var label = new Rect(5, 39, 128, 205);
        using (context.PushClip(label))
        {
            if (Artwork is { } artwork)
            {
                double fill = Math.Max(label.Width / artwork.Size.Width, label.Height / artwork.Size.Height);
                double w = artwork.Size.Width * fill, h = artwork.Size.Height * fill;
                context.DrawImage(artwork, new Rect(label.Center.X - w / 2, label.Center.Y - h / 2, w, h));
            }
            else
            {
                context.DrawRectangle(Brushes.Black, null, label);
                context.DrawRectangle(new SolidColorBrush(Accent), null, new Rect(5, 39, 45, 205));
                using var rotate = context.PushTransform(Matrix.CreateRotation(Math.PI / 2) * Matrix.CreateTranslation(138, 0));
                Label(Film, 62, 46, 15.5, White);
                Label(Date, 62, 71, 12.5, White);
                Label(Process, 62, 100, 12.5, Brushes.Black);
                if (Count > 0) Label($"{Count} EXP", 62, 15, 12.5, White);
            }
            context.DrawRectangle(LabelShade, null, label);
        }
        Metal(new Rect(1, 28, 136, 15), 4);
        Metal(new Rect(1, 241, 136, 14), 4);

        void Metal(Rect rect, double radius)
        {
            context.DrawRectangle(metal, Rim, rect, radius, radius);
            context.DrawRectangle(CapShade, null, rect, radius, radius);
        }

        void Label(string text, double x, double y, double size, IBrush brush)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, brush)
            {
                MaxTextWidth = 174, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(formatted, new Point(x, y));
        }
    }

    internal static Bitmap? LoadArtwork(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 2_700_000) return null;
        try { using var buffer = new MemoryStream(Convert.FromBase64String(data)); return new Bitmap(buffer); }
        catch (Exception) { return null; }
    }

    private static LinearGradientBrush Gradient(bool vertical, params string[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(vertical ? 0 : 1, vertical ? 1 : 0, RelativeUnit.Relative),
        };
        for (int i = 0; i < stops.Length; i++)
            brush.GradientStops.Add(new GradientStop(Color.Parse(stops[i]), (double)i / (stops.Length - 1)));
        return brush;
    }
}

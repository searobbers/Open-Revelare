using Avalonia;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Models;

/// <summary>The seam and film edges in normalized coordinates of the canister artwork.</summary>
internal readonly record struct FilmConnectionGuides(double X, double Top, double Bottom)
{
    internal const double MinimumSpan = .10;
    internal static FilmConnectionGuides Default => new(.96, .16, .93);
    internal double Span => Bottom - Top;

    internal static FilmConnectionGuides From(Project.RollCanister? canister)
    {
        var defaults = Default;
        double x = Coordinate(canister?.ConnectionX, defaults.X);
        if (canister is { ConnectionTop: { } top, ConnectionBottom: { } bottom }
            && double.IsFinite(top) && double.IsFinite(bottom))
        {
            top = Math.Clamp(top, 0, 1 - MinimumSpan);
            bottom = Math.Clamp(bottom, top + MinimumSpan, 1);
            return new(x, top, bottom);
        }

        // Keep the saved seam centered where an older project placed its crosshair.
        double half = defaults.Span / 2;
        double center = Coordinate(canister?.ConnectionY, (defaults.Top + defaults.Bottom) / 2);
        double legacyTop = Math.Clamp(center - half, 0, 1 - defaults.Span);
        return new(x, legacyTop, legacyTop + defaults.Span);
    }

    internal Point TopIn(Rect artwork) => new(artwork.X + X * artwork.Width, artwork.Y + Top * artwork.Height);
    internal double HeightIn(Rect artwork) => Span * artwork.Height;

    private static double Coordinate(double? value, double fallback) =>
        value is double n && double.IsFinite(n) ? Math.Clamp(n, 0, 1) : fallback;
}

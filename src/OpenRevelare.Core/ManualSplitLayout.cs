using System.Collections.Immutable;

namespace OpenRevelare.Core;

/// <summary>Cut lines and discarded cells in the displayed, already cropped frame.</summary>
public sealed record ManualSplitLayout(Guid Id, ImmutableArray<double> Horizontal,
    ImmutableArray<double> Vertical, ImmutableArray<int> Discarded)
{
    public ManualSplitOrigin? Origin { get; init; }
    public Guid? SyncedFromId { get; init; }

    internal bool IsValid => Id != Guid.Empty && !Horizontal.IsDefault && !Vertical.IsDefault
        && !Discarded.IsDefault && Horizontal.Length + Vertical.Length > 0
        && ValidLines(Horizontal) && ValidLines(Vertical)
        && Discarded.All(index => index >= 0 && index < (Horizontal.Length + 1) * (Vertical.Length + 1));

    private static bool ValidLines(ImmutableArray<double> lines)
    {
        double previous = 0;
        foreach (double position in lines)
        {
            if (!double.IsFinite(position) || position <= previous || position >= 1) return false;
            previous = position;
        }
        return true;
    }

    public IEnumerable<(double X, double Y, double W, double H)> KeptRegions()
    {
        var discarded = Discarded.ToHashSet();
        int index = 0;
        foreach (var region in Regions(Horizontal, Vertical))
            if (!discarded.Contains(index++)) yield return region;
    }

    public static IEnumerable<(double X, double Y, double W, double H)> Regions(
        IReadOnlyList<double> horizontal, IReadOnlyList<double> vertical)
    {
        double top = 0;
        for (int row = 0; row <= horizontal.Count; row++)
        {
            double bottom = row < horizontal.Count ? horizontal[row] : 1;
            double left = 0;
            for (int column = 0; column <= vertical.Count; column++)
            {
                double right = column < vertical.Count ? vertical[column] : 1;
                yield return (left, top, right - left, bottom - top);
                left = right;
            }
            top = bottom;
        }
    }
}

/// <summary>The source geometry and any parent cut to restore when clearing a split.</summary>
public sealed record ManualSplitOrigin((double X, double Y, double W, double H)? Crop,
    (double X, double Y, double W, double H)? Cell, int QuarterTurns, bool FlipH, bool FlipV, double Rotation,
    Guid? ParentId, ManualSplitLayout? ParentLayout);

using System.Collections.Immutable;
using OpenRevelare.Core;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Models;

internal sealed class ManualSplitDraft
{
    internal readonly record struct Line(bool Horizontal, int Index);
    internal readonly record struct Region(double X, double Y, double W, double H, bool Discarded);

    private readonly List<double> _horizontal;
    private readonly List<double> _vertical;
    private readonly Dictionary<int, bool> _overrides = new();
    private readonly Guid _id;
    private PresentationScene? _scene;
    private int[]? _blackCounts;
    private const double MinGap = 0.002;
    private const float BlackLuminance = 0.003f; // approximately 10/255 in sRGB

    internal IReadOnlyList<double> Horizontal => _horizontal;
    internal IReadOnlyList<double> Vertical => _vertical;
    internal IReadOnlyList<Region> Regions { get; private set; } = [];
    internal bool HasLines => _horizontal.Count + _vertical.Count > 0;

    internal ManualSplitDraft(PresentationScene scene, ManualSplitLayout? saved)
    {
        _id = saved?.Id ?? Guid.NewGuid();
        _horizontal = saved?.Horizontal.ToList() ?? [];
        _vertical = saved?.Vertical.ToList() ?? [];
        SetScene(scene);
        if (saved is null) return;
        var discarded = saved.Discarded.ToHashSet();
        for (int i = 0; i < Regions.Count; i++)
            if (Regions[i].Discarded != discarded.Contains(i)) _overrides[i] = discarded.Contains(i);
        RefreshRegions();
    }

    internal void SetScene(PresentationScene scene)
    {
        if (ReferenceEquals(scene, _scene)) return;
        _scene = scene;
        _blackCounts = null;
        RefreshRegions();
    }

    internal bool AddLine(bool horizontal, double position) => AddLine(horizontal, position, MinGap);

    private bool AddLine(bool horizontal, double position, double minGap)
    {
        List<double> axis = horizontal ? _horizontal : _vertical;
        int index = axis.BinarySearch(position);
        if (index >= 0) return false;
        index = ~index;
        double previous = index > 0 ? axis[index - 1] : 0;
        double next = index < axis.Count ? axis[index] : 1;
        if (position - previous < minGap || next - position < minGap) return false;

        int oldColumns = _vertical.Count + 1;
        var overrides = _overrides.ToArray();
        axis.Insert(index, position);
        int columns = _vertical.Count + 1;
        _overrides.Clear();
        foreach (var (cell, discard) in overrides)
        {
            int row = cell / oldColumns, column = cell % oldColumns;
            int newRow = horizontal && row > index ? row + 1 : row;
            int newColumn = !horizontal && column > index ? column + 1 : column;
            int first = newRow * columns + newColumn;
            _overrides[first] = discard;
            if (horizontal ? row == index : column == index)
                _overrides[first + (horizontal ? columns : 1)] = discard;
        }
        RefreshRegions();
        return true;
    }

    internal void MoveLine(Line line, double position)
    {
        List<double> axis = line.Horizontal ? _horizontal : _vertical;
        double previous = line.Index > 0 ? axis[line.Index - 1] : 0;
        double next = line.Index + 1 < axis.Count ? axis[line.Index + 1] : 1;
        double min = Math.Min(axis[line.Index], previous + MinGap);
        double max = Math.Max(axis[line.Index], next - MinGap);
        double clamped = Math.Clamp(position, min, max);
        if (clamped == axis[line.Index]) return;
        axis[line.Index] = clamped;
        RefreshRegions();
    }

    internal void RemoveLine(Line line)
    {
        List<double> axis = line.Horizontal ? _horizontal : _vertical;
        int oldColumns = _vertical.Count + 1;
        var overrides = _overrides.ToArray();
        axis.RemoveAt(line.Index);
        int columns = _vertical.Count + 1;
        _overrides.Clear();
        foreach (var (cell, discard) in overrides)
        {
            int row = cell / oldColumns, column = cell % oldColumns;
            int along = line.Horizontal ? row : column;
            // Reclassify the merged cells, while keeping manual decisions in untouched cells.
            if (along == line.Index || along == line.Index + 1) continue;
            if (line.Horizontal && row > line.Index) row--;
            if (!line.Horizontal && column > line.Index) column--;
            _overrides[row * columns + column] = discard;
        }
        RefreshRegions();
    }

    internal int RegionIndex(double x, double y)
    {
        int column = _vertical.Count(line => x >= line);
        int row = _horizontal.Count(line => y >= line);
        return row * (_vertical.Count + 1) + column;
    }

    internal void ToggleRegion(int index)
    {
        if (!HasLines) return;
        _overrides[index] = !Regions[index].Discarded;
        RefreshRegions();
    }

    internal void AddFilmBaseBands(IReadOnlyList<FilmBaseBandDetector.Band> bands)
    {
        var scene = _scene!;
        double xTolerance = 0.5 / scene.Size.Width;
        double yTolerance = 0.5 / scene.Size.Height;
        foreach (var band in bands)
        {
            double minGap = band.Horizontal ? yTolerance : xTolerance;
            if (band.Start > 0) AddLine(band.Horizontal, band.Start, minGap);
            if (band.End < 1) AddLine(band.Horizontal, band.End, minGap);
        }
        for (int i = 0; i < Regions.Count; i++)
        {
            var region = Regions[i];
            if (bands.Any(band => band.Horizontal
                ? region.Y >= band.Start - yTolerance && region.Y + region.H <= band.End + yTolerance
                : region.X >= band.Start - xTolerance && region.X + region.W <= band.End + xTolerance))
                _overrides[i] = true;
        }
        RefreshRegions();
    }

    internal ManualSplitLayout ToLayout() => new(_id, _horizontal.ToImmutableArray(), _vertical.ToImmutableArray(),
        Regions.Select((region, index) => region.Discarded ? index : -1).Where(index => index >= 0).ToImmutableArray());

    private void RefreshRegions()
    {
        if (!HasLines) { Regions = []; return; }
        Regions = ManualSplitLayout.Regions(_horizontal, _vertical).Select((bounds, index) => new Region(
            bounds.X, bounds.Y, bounds.W, bounds.H,
            _overrides.TryGetValue(index, out bool discard) ? discard : ShouldDiscard(bounds))).ToArray();
    }

    private bool ShouldDiscard((double X, double Y, double W, double H) bounds)
    {
        if (bounds.W * bounds.H < 0.1 - 1e-12) return true;
        PresentationScene scene = _scene!;
        int width = scene.Size.Width, height = scene.Size.Height;
        double pixelWidth = bounds.W * width, pixelHeight = bounds.H * height;
        if (Math.Max(pixelWidth, pixelHeight) > 3 * Math.Min(pixelWidth, pixelHeight) + 1e-9) return true;

        int x0 = (int)Math.Round(bounds.X * width), x1 = (int)Math.Round((bounds.X + bounds.W) * width);
        int y0 = (int)Math.Round(bounds.Y * height), y1 = (int)Math.Round((bounds.Y + bounds.H) * height);
        int area = (x1 - x0) * (y1 - y0);
        if (area == 0) return true;
        int[] counts = _blackCounts ??= CountBlackPixels(scene);
        int stride = width + 1;
        int black = counts[y1 * stride + x1] - counts[y1 * stride + x0]
                  - counts[y0 * stride + x1] + counts[y0 * stride + x0];
        return black > area * 0.8;
    }

    private static int[] CountBlackPixels(PresentationScene scene)
    {
        int width = scene.Size.Width, height = scene.Size.Height, stride = width + 1;
        var counts = new int[stride * (height + 1)];
        var pixels = scene.LinearExtendedSrgbRgba.AsSpan();
        for (int y = 0; y < height; y++)
        {
            int row = 0;
            for (int x = 0; x < width; x++)
            {
                int pixel = 4 * (y * width + x);
                float luminance = 0.2126f * (float)pixels[pixel] + 0.7152f * (float)pixels[pixel + 1]
                    + 0.0722f * (float)pixels[pixel + 2];
                if (luminance <= BlackLuminance * (float)pixels[pixel + 3]) row++;
                counts[(y + 1) * stride + x + 1] = counts[y * stride + x + 1] + row;
            }
        }
        return counts;
    }
}

using System.Numerics;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Models;

/// <summary>Find film base between developed frames and the outer edges of the scan.</summary>
internal static class FilmBaseBandDetector
{
    internal readonly record struct Band(bool Horizontal, double Start, double End);
    private readonly record struct Perforation(double Centre, int Inner, int Width);

    private enum Search { AllBands, OuterBorders, BordersInPhoto, InterruptedSeparator }
    private const float DarkFilm = 0.008f;
    private const float TintedFilm = 0.045f;

    internal static IReadOnlyList<Band> Detect(PresentationScene scene)
    {
        bool? horizontalLeak = FindLightLeak(scene, horizontal: true);
        bool? verticalLeak = FindLightLeak(scene, horizontal: false);
        var horizontal = DetectBands(scene, true, scene.Size.Width, verticalLeak);
        var vertical = DetectBands(scene, false, scene.Size.Height, horizontalLeak);
        // A tilted scan can show the edge of the film on only one of the photographs.
        // Look for those edges within the gaps between confirmed bands on the other axis.
        var horizontalEdges = Merge(horizontal.Concat(DetectLaneEdges(scene, true, scene.Size.Width, vertical)));
        var verticalEdges = Merge(vertical.Concat(DetectLaneEdges(scene, false, scene.Size.Height, horizontal)));
        var horizontalMargins = Merge(horizontalEdges.Concat(DetectBrightMargins(scene, true, horizontalEdges, verticalEdges, horizontalLeak)));
        var verticalMargins = Merge(verticalEdges.Concat(DetectBrightMargins(scene, false, verticalEdges, horizontalEdges, verticalLeak)));
        // A small frame surrounded by backlight can leave too little dark coverage to seed the
        // usual passes. Require a closed white surround before searching farther in from the edges.
        var insetFrame = HasOuterPair(horizontalMargins) && HasOuterPair(verticalMargins) ? [] : DetectInsetFrame(scene);
        return [.. FinishAxis(true, horizontalMargins, verticalMargins), .. FinishAxis(false, verticalMargins, horizontalMargins)];

        IReadOnlyList<Band> FinishAxis(bool horizontal, IReadOnlyList<Band> margins, IReadOnlyList<Band> crossBands)
        {
            var perforations = DetectPerforationMargins(scene, horizontal).ToArray();
            var bands = Merge(margins.Concat(insetFrame.Where(band => band.Horizontal == horizontal)).Concat(perforations));
            if (perforations.Length != 1 || HasOuterPair(bands)) return bands;

            // A confirmed row also supports finding the opposite white film edge when its
            // holes blend into the backlight and can no longer be separated individually.
            return Merge(bands.Concat(DetectBrightMargins(scene, horizontal, bands, crossBands, null, hasPerforationRow: true)));
        }
    }

    private static IEnumerable<Band> DetectPerforationMargins(PresentationScene scene, bool horizontal)
    {
        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        int across = horizontal ? scene.Size.Width : scene.Size.Height;
        if (length < 64 || across < 96) yield break;

        foreach (bool leading in new[] { true, false })
        {
            var holes = FindPerforations(scene, horizontal, leading, length, across);
            int depth = PerforationRowDepth(holes);
            if (depth == 0 || depth > length / 4) continue;
            yield return leading ? new Band(horizontal, 0, (double)depth / length)
                : new Band(horizontal, (double)(length - depth) / length, 1);
        }
    }

    private static List<Perforation> FindPerforations(PresentationScene scene, bool horizontal, bool leading,
        int length, int across)
    {
        int depthLimit = length / 4;
        var remaining = new bool[across * depthLimit];
        for (int depth = 0; depth < depthLimit; depth++)
        for (int sample = 0; sample < across; sample++)
            remaining[depth * across + sample] = IsBright(scene, horizontal, leading ? depth : length - 1 - depth, sample);

        var queue = new Queue<int>();
        var holes = new List<Perforation>();
        for (int i = 0; i < remaining.Length; i++)
        {
            if (!remaining[i]) continue;
            int left = across, right = 0, outer = depthLimit, inner = 0, area = 0;
            Visit(i);
            while (queue.TryDequeue(out int pixel))
            {
                int sample = pixel % across, depth = pixel / across;
                left = Math.Min(left, sample);
                right = Math.Max(right, sample);
                outer = Math.Min(outer, depth);
                inner = Math.Max(inner, depth);
                area++;
                if (sample > 0) Visit(pixel - 1);
                if (sample + 1 < across) Visit(pixel + 1);
                if (depth > 0) Visit(pixel - across);
                if (depth + 1 < depthLimit) Visit(pixel + across);
            }

            int width = right - left + 1, height = inner - outer + 1;
            if (left == 0 || right == across - 1 || inner == depthLimit - 1
                || width < Math.Max(4, across / 85) || width > across * 0.13 || height < 3
                || height > width * 1.4 || (outer > 0 && height < width * 0.18)
                || area < (double)width * height * 0.58) continue;
            holes.Add(new Perforation((left + right) / 2.0, inner, width));
        }
        holes.Sort((a, b) => a.Centre.CompareTo(b.Centre));
        return holes;

        void Visit(int pixel)
        {
            if (!remaining[pixel]) return;
            remaining[pixel] = false;
            queue.Enqueue(pixel);
        }
    }

    private static int PerforationRowDepth(IReadOnlyList<Perforation> holes)
    {
        int depth = 0;
        var row = new List<Perforation>();
        for (int i = 0; i < holes.Count; i++)
        for (int j = i + 1; j < holes.Count; j++)
        {
            var first = holes[i];
            var next = holes[j];
            double pitch = next.Centre - first.Centre;
            if (pitch > first.Width * 4) break;
            if (pitch < first.Width * 1.65 || !MatchesSize(next) || Math.Abs(next.Inner - first.Inner) > pitch * 0.16) continue;
            double slope = (next.Inner - first.Inner) / pitch;
            if (Math.Abs(slope) > 0.05) continue;
            row.Clear();
            row.Add(first);
            row.Add(next);
            int previous = 1;
            for (int k = j + 1; k < holes.Count; k++)
            {
                var hole = holes[k];
                double spacing = (hole.Centre - first.Centre) / pitch;
                int index = (int)Math.Round(spacing);
                if (index > previous + 2) break;
                if (index <= previous || Math.Abs(spacing - index) > 0.21 || !MatchesSize(hole)
                    || Math.Abs(hole.Inner - first.Inner - slope * (hole.Centre - first.Centre)) > pitch * 0.15) continue;
                row.Add(hole);
                previous = index;
            }

            if (row.Count < 4 || row.Count < (previous + 1) * 0.65) continue;
            // The extra pixels cover the rounded, anti-aliased rim outside the bright core.
            int inside = row.Max(hole => hole.Inner + Math.Max(2, (int)Math.Ceiling(hole.Width * 0.10)));
            depth = Math.Max(depth, inside);

            bool MatchesSize(Perforation hole) => hole.Width >= first.Width * 0.68 && hole.Width <= first.Width * 1.45;
        }
        return depth;
    }

    private static bool HasOuterPair(IReadOnlyList<Band> bands) =>
        bands.Count >= 2 && bands[0].Start == 0 && bands[^1].End == 1;

    private static IReadOnlyList<Band> DetectInsetFrame(PresentationScene scene)
    {
        var bounds = new List<Band>(4);
        foreach (bool horizontal in new[] { true, false })
        {
            int length = horizontal ? scene.Size.Height : scene.Size.Width;
            int across = horizontal ? scene.Size.Width : scene.Size.Height;
            if (length < 48 || across < 48) return [];
            int start = across / 5, end = across - start;
            int depth = length / 4;
            if (FindBrightMargin(scene, horizontal, length, start, end, [], depth, 0.45, leading: true, wideMargin: true) is not { } first
                || FindBrightMargin(scene, horizontal, length, start, end, [], depth, 0.45, leading: false, wideMargin: true) is not { } last
                || first.End < 0.025 || last.Start > 0.975 || last.Start - first.End < 0.50) return [];
            bounds.Add(first);
            bounds.Add(last);
        }
        return bounds.Any(band => band.End - band.Start > 0.125) ? bounds : [];
    }

    private static IReadOnlyList<Band> DetectBands(PresentationScene scene, bool horizontal, int across, bool? leakAtStart)
    {
        var bands = DetectAxis(scene, horizontal, 0, across);
        bands.AddRange(DetectAxis(scene, horizontal, 0, across, Search.OuterBorders, TintedFilm));
        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        if (leakAtStart is { } leading)
        {
            // Sample the clear part of the scan. The divider may still be straight and dark
            // here even when it vanishes into the coloured flare at the far end.
            int start = leading ? across * 3 / 10 : across / 16;
            int end = leading ? across - across / 16 : across * 7 / 10;
            var recovered = DetectAxis(scene, horizontal, start, end, Search.InterruptedSeparator);
            foreach (var band in recovered)
                if (!bands.Any(existing => existing.Start <= band.End && existing.End >= band.Start)) bands.Add(band);
            if (!bands.Any(band => band.Start == 0)
                && FindBrightMargin(scene, horizontal, length, start, end, [], length / 6, 0.55, leading: true) is { } first)
                bands.Add(first);
            if (!bands.Any(band => band.End == 1)
                && FindBrightMargin(scene, horizontal, length, start, end, [], length / 6, 0.55, leading: false) is { } last)
                bands.Add(last);
        }
        if (bands.Count == 0) return bands;
        // At the end of a strip, the blank area can occupy more space than the photograph.
        // Treat it as part of the outer border when nearly the whole area is white.
        var result = Merge(bands).ToArray();
        if (IsBlankOutside(scene, horizontal, (int)Math.Round(result[0].Start * length), leading: true))
            result[0] = result[0] with { Start = 0 };
        if (IsBlankOutside(scene, horizontal, (int)Math.Round((1 - result[^1].End) * length), leading: false))
            result[^1] = result[^1] with { End = 1 };
        return result;
    }

    private static bool? FindLightLeak(PresentationScene scene, bool horizontal)
    {
        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        int across = horizontal ? scene.Size.Width : scene.Size.Height;
        if (length < 48 || across < 48) return null;
        if (HasBrightRim(scene, horizontal, length - 1, across / 12, across - across / 12) && HasCyanFlare(0, 1)) return true;
        if (HasBrightRim(scene, horizontal, 0, across / 12, across - across / 12) && HasCyanFlare(length - 1, -1)) return false;
        return null;

        bool HasCyanFlare(int edge, int direction)
        {
            const int samples = 48;
            if (!HasBrightRim(scene, horizontal, edge, across / 12, across - across / 12, 0.40)) return false;
            int tintedRows = 0;
            for (int percent = 4; percent <= 12; percent += 2)
            {
                int tinted = 0;
                int line = edge + direction * length * percent / 100;
                for (int n = 0; n < samples; n++)
                {
                    int sample = across / 12 + n * (across - 2 * (across / 12)) / samples;
                    var (r, g, b, alpha) = Pixel(scene, horizontal, line, sample);
                    if (alpha > 0 && Math.Min(g, b) > 0.14f * alpha && Math.Min(g, b) - r > 0.07f * alpha) tinted++;
                }
                if (tinted >= samples * 0.20) tintedRows++;
            }
            return tintedRows >= 2;
        }
    }

    private static bool IsBlankOutside(PresentationScene scene, bool horizontal, int depth, bool leading)
    {
        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        int across = horizontal ? scene.Size.Width : scene.Size.Height;
        if (depth <= length / 13) return false;
        int bright = 0;
        const int lines = 12;
        for (int n = 0; n < lines; n++)
        {
            int offset = n * depth / lines;
            int line = leading ? offset : length - 1 - offset;
            if (HasBrightRim(scene, horizontal, line, across / 12, across - across / 12)) bright++;
        }
        return bright >= lines - 1;
    }

    private static IEnumerable<Band> DetectLaneEdges(PresentationScene scene, bool horizontal, int across,
        IReadOnlyList<Band> crossBands)
    {
        if (crossBands.Count == 0) yield break;
        int start = 0;
        foreach (var band in crossBands.Append(new Band(!horizontal, 1, 1)))
        {
            int end = (int)Math.Round(band.Start * across);
            if (end - start >= across * 0.18)
            {
                foreach (var edge in DetectAxis(scene, horizontal, start, end, Search.BordersInPhoto)) yield return edge;
                foreach (var edge in DetectAxis(scene, horizontal, start, end, Search.BordersInPhoto, TintedFilm)) yield return edge;
            }
            start = (int)Math.Round(band.End * across);
        }
    }

    private static IReadOnlyList<Band> Merge(IEnumerable<Band> bands)
    {
        var merged = new List<Band>();
        foreach (var band in bands.OrderBy(band => band.Start))
        {
            if (merged.Count > 0 && band.Start <= merged[^1].End)
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, band.End) };
            else
                merged.Add(band);
        }
        return merged;
    }

    private static List<Band> DetectAxis(PresentationScene scene, bool horizontal, int acrossStart, int acrossEnd,
        Search search = Search.AllBands, float darkLimit = DarkFilm)
    {
        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        int across = acrossEnd - acrossStart;
        if (length < 48 || across < 32) return [];
        int inset = across / 12;
        int samples = Math.Min(192, across - 2 * inset);
        var coverage = new double[length];
        var fullSpan = new bool[length];
        for (int line = 0; line < length; line++)
        {
            int dark = 0, segmentDark = 0, segmentStart = 0;
            bool spans = true;
            for (int n = 0; n < samples; n++)
            {
                int sample = acrossStart + inset + n * (across - 2 * inset) / samples;
                if (IsDark(scene, horizontal, line, sample, darkLimit)) segmentDark++;
                if (n + 1 != samples && (n + 1) * 4 / samples == n * 4 / samples) continue;
                spans &= segmentDark >= (n + 1 - segmentStart) * 0.65;
                dark += segmentDark;
                segmentDark = 0;
                segmentStart = n + 1;
            }
            coverage[line] = (double)dark / samples;
            fullSpan[line] = spans && coverage[line] >= 0.85;
        }

        int flank = Math.Max(4, length / 55);
        int contrastWindow = search == Search.OuterBorders ? Math.Max(flank, length / 28) : flank;
        int minWidth = Math.Max(2, (int)Math.Ceiling(length * 0.003));
        // A narrow bright strip outside a nearly continuous black border can be the scanner
        // backlight or light leaking in from outside the film. Keep the photo-side cut only.
        // For a border visible in just one photo, require evidence closer to the image edge.
        int fringe = Math.Max(2, length / (search switch
        {
            Search.OuterBorders => 11,
            Search.BordersInPhoto => 100,
            _ => 13,
        }));
        int leadingFringe = search != Search.AllBands && HasBrightRim(scene, horizontal, 0, acrossStart, acrossEnd)
            ? length / 8 : fringe;
        int trailingFringe = search != Search.AllBands && HasBrightRim(scene, horizontal, length - 1, acrossStart, acrossEnd)
            ? length / 8 : fringe;
        var bands = new List<Band>();
        for (int end = 0; end < length;)
        {
            if (!fullSpan[end]) { end++; continue; }
            int start = end++;
            while (end < length && fullSpan[end]) end++;
            bool leading = start <= leadingFringe;
            bool trailing = length - end <= trailingFringe;
            if (leading && trailing) continue;
            if (!leading && !trailing && (search is not (Search.AllBands or Search.InterruptedSeparator) || end - start < minWidth)) continue;
            if (search == Search.InterruptedSeparator && !leading && !trailing
                && (start < length / 10 || end > length - length / 10 || end - start > length / 12)) continue;
            double exterior = Math.Max(
                leading ? 0 : Mean(Math.Max(0, start - contrastWindow), start),
                trailing ? 0 : Mean(end, Math.Min(length, end + contrastWindow)));
            double minContrast = end - start < minWidth && start > 1 && end < length - 1 ? 0.55 : 0.28;
            if (Mean(start, end) - exterior < minContrast) continue;
            int left = leading ? 0 : start - EdgeTrim(scene, horizontal, acrossStart, acrossEnd, start, -1,
                Math.Min(flank, start), darkLimit);
            int right = trailing ? length : end + EdgeTrim(scene, horizontal, acrossStart, acrossEnd, end - 1, 1,
                Math.Min(flank, length - end), darkLimit);
            bands.Add(new Band(horizontal, (double)left / length, (double)right / length));
        }
        return bands;

        double Mean(int start, int end)
        {
            double sum = 0;
            for (int i = start; i < end; i++) sum += coverage[i];
            return sum / (end - start);
        }
    }

    private static int EdgeTrim(PresentationScene scene, bool horizontal, int acrossStart, int acrossEnd, int core,
        int direction, int limit, float darkLimit)
    {
        int across = acrossEnd - acrossStart;
        int samples = Math.Min(192, across);
        float edgeLimit = Math.Max(darkLimit, 0.018f);
        Span<int> extensions = stackalloc int[samples];
        int count = 0;
        for (int n = 0; n < samples; n++)
        {
            int sample = acrossStart + n * (across - 1) / (samples - 1);
            if (!IsDark(scene, horizontal, core, sample, darkLimit)) continue;
            // Follow each strip of connected near-black pixels independently so a slanted
            // edge or a dim transition can extend beyond the dense center of the band.
            int steps = 1;
            while (steps <= limit && IsDark(scene, horizontal, core + direction * steps, sample, edgeLimit))
                steps++;
            // Strips that never leave the dark region are likely a border or a shadow.
            if (steps <= limit) extensions[count++] = steps - 1;
        }

        extensions[..count].Sort();
        int edge = count == 0 ? 0 : extensions[(98 * count - 1) / 100];
        return edge + 1; // One preview pixel on the photograph side protects against resampling and crop rounding.
    }

    private static IEnumerable<Band> DetectBrightMargins(PresentationScene scene, bool horizontal,
        IReadOnlyList<Band> bands, IReadOnlyList<Band> crossBands, bool? leakAtStart, bool hasPerforationRow = false)
    {
        // At least one dark border is enough to support a bright edge on a single-frame scan.
        // Without that evidence, only accept very narrow rims with a continuous transition.
        bool hasBorder = bands.Concat(crossBands).Any(band => band.Start == 0 || band.End == 1);
        int across = horizontal ? scene.Size.Width : scene.Size.Height;
        int start = crossBands.Count > 0 && crossBands[0].Start == 0
            ? (int)Math.Ceiling(crossBands[0].End * across) : across / 12;
        int end = crossBands.Count > 0 && crossBands[^1].End == 1
            ? (int)Math.Floor(crossBands[^1].Start * across) : across - across / 12;
        if (end - start < Math.Max(32, across * 0.18)) yield break;
        bool betweenBorders = crossBands.Count >= 2 && crossBands[0].Start == 0 && crossBands[^1].End == 1;
        double support = betweenBorders || hasPerforationRow ? 0.30 : hasBorder ? 0.55 : 0.85;

        int length = horizontal ? scene.Size.Height : scene.Size.Width;
        if (length < 48) yield break;
        int searchDepth = hasBorder ? length / 6 : Math.Max(2, length / 80) + Math.Max(4, length / 110);
        if (!bands.Any(band => band.Start == 0)
            && FindBrightMargin(scene, horizontal, length, start, end, crossBands, searchDepth, support, leading: true,
                interruptedRim: leakAtStart == true) is { } leading)
            yield return leading;
        if (!bands.Any(band => band.End == 1)
            && FindBrightMargin(scene, horizontal, length, start, end, crossBands, searchDepth, support, leading: false,
                interruptedRim: leakAtStart == false) is { } trailing)
            yield return trailing;
    }

    private static Band? FindBrightMargin(PresentationScene scene, bool horizontal, int length, int start, int end,
        IReadOnlyList<Band> crossBands, int searchDepth, double support, bool leading, bool wideMargin = false, bool interruptedRim = false)
    {
        if (length < 48 || end - start < 32) return null;
        int edge = leading ? 0 : length - 1;
        if (!HasBrightRim(scene, horizontal, edge, start, end, interruptedRim ? 0.40 : 0.85)) return null;
        int across = horizontal ? scene.Size.Width : scene.Size.Height;
        int samples = Math.Min(96, end - start);
        int run = Math.Max(4, length / 110);
        var points = new List<(int Sample, int Depth)>();
        var rays = new List<(int Index, int Sample)>();
        for (int n = 0; n < samples; n++)
        {
            int sample = start + n * (end - start - 1) / (samples - 1);
            double position = (sample + 0.5) / across;
            if (crossBands.Any(band => position >= band.Start && position <= band.End)) continue;
            if (!IsBright(scene, horizontal, edge, sample)) continue;

            int content = 0;
            for (int d = 1; d < searchDepth; d++)
            {
                content = IsPhoto(scene, horizontal, LineAt(d), sample) ? content + 1 : 0;
                if (content != run) continue;
                points.Add((n, d - run + 1));
                rays.Add((n, sample));
                break;
            }
        }

        int fit = AlignMargin(points, samples, end - start, interruptedRim ? 0.30 : support,
            Math.Max(2, length / (interruptedRim ? 90 : 165)));
        if (fit == 0 && interruptedRim)
            fit = AlignMargin(points, samples, end - start, 0.24, Math.Max(2, length / 72));
        if (fit == 0) return null;
        int cut = fit + 1;
        if (cut >= length / 50)
        {
            // The white margin can fade into a dark rim that blends into the image content.
            // Look past the fade for a second, aligned step on the photograph side.
            int inner = FindInnerEdge(cut, length / 21);
            if (inner == 0 && wideMargin) inner = FindInnerEdge(cut, length / 16);
            if (inner > 0) cut = inner + 2;
        }
        return leading ? new Band(horizontal, 0, (double)cut / length)
            : new Band(horizontal, 1 - (double)cut / length, 1);

        int FindInnerEdge(int margin, int reach)
        {
            var transitions = new List<(int Sample, int Depth)>();
            int from = margin + Math.Max(2, length / 125);
            int to = Math.Min(length - 2, margin + reach);
            foreach (var ray in rays)
            {
                double strongest = 0.035;
                int best = 0;
                for (int depth = from; depth < to; depth++)
                {
                    Vector3 outside = (Color(LineAt(depth - 2), ray.Sample) + Color(LineAt(depth - 1), ray.Sample)) / 2;
                    if (Vector3.Dot(outside, new Vector3(0.2126f, 0.7152f, 0.0722f)) > 0.085f) continue;
                    Vector3 inside = (Color(LineAt(depth), ray.Sample) + Color(LineAt(depth + 1), ray.Sample)) / 2;
                    Vector3 rise = Vector3.SquareRoot(inside) - Vector3.SquareRoot(outside);
                    double strength = Math.Max(rise.X, Math.Max(rise.Y, rise.Z));
                    if (strength <= strongest) continue;
                    strongest = strength;
                    best = depth;
                }
                if (best > 0) transitions.Add((ray.Index, best));
            }
            return AlignMargin(transitions, samples, end - start, 0.45, Math.Max(2, length / 360));
        }

        int LineAt(int depth) => leading ? depth : edge - depth;
        Vector3 Color(int line, int sample)
        {
            var (r, g, b, alpha) = Pixel(scene, horizontal, line, sample);
            return alpha > 0 ? Vector3.Max(new Vector3(r, g, b) / alpha, Vector3.Zero) : Vector3.Zero;
        }
    }

    private static int AlignMargin(List<(int Sample, int Depth)> points, int samples, int across,
        double supportFraction, int tolerance)
    {
        int minSupport = (int)Math.Ceiling(samples * supportFraction);
        if (points.Count < minSupport) return 0;
        int bestSupport = 0, bestDepth = 0;
        for (int i = 0; i < points.Count; i++)
        for (int j = i + 1; j < points.Count; j++)
        {
            var first = points[i];
            var last = points[j];
            int span = last.Sample - first.Sample;
            if (span < samples * 0.45) continue;
            double slope = (double)(last.Depth - first.Depth) / span;
            if (Math.Abs(slope * samples) > across * 0.05) continue;
            int support = 0, deepest = 0;
            foreach (var point in points)
            {
                double expected = first.Depth + slope * (point.Sample - first.Sample);
                if (Math.Abs(point.Depth - expected) > tolerance) continue;
                support++;
                deepest = Math.Max(deepest, point.Depth);
            }
            if (support < bestSupport || (support == bestSupport && deepest >= bestDepth)) continue;
            bestSupport = support;
            bestDepth = deepest;
        }
        return bestSupport >= minSupport ? bestDepth : 0;
    }

    private static bool HasBrightRim(PresentationScene scene, bool horizontal, int line, int start, int end, double fraction = 0.85)
    {
        int samples = Math.Min(96, end - start);
        int bright = 0;
        for (int n = 0; n < samples; n++)
            if (IsBright(scene, horizontal, line, start + n * (end - start) / samples)) bright++;
        return bright >= samples * fraction;
    }

    private static bool IsDark(PresentationScene scene, bool horizontal, int line, int sample, float threshold)
    {
        var (r, g, b, alpha) = Pixel(scene, horizontal, line, sample);
        return alpha > 0 && 0.2126f * r + 0.7152f * g + 0.0722f * b <= threshold * alpha;
    }

    private static bool IsBright(PresentationScene scene, bool horizontal, int line, int sample)
    {
        var (r, g, b, alpha) = Pixel(scene, horizontal, line, sample);
        return alpha > 0 && Math.Min(r, Math.Min(g, b)) >= 0.82f * alpha;
    }

    private static bool IsPhoto(PresentationScene scene, bool horizontal, int line, int sample)
    {
        var (r, g, b, alpha) = Pixel(scene, horizontal, line, sample);
        // Warm light leaking around the film or through a perforation can interrupt a white rim.
        bool warmLeak = r > 0.58f * alpha && r - g > 0.14f * alpha && r - b > 0.22f * alpha;
        return alpha > 0 && !warmLeak && Math.Min(r, Math.Min(g, b)) < 0.715f * alpha;
    }

    private static (float R, float G, float B, float Alpha) Pixel(PresentationScene scene, bool horizontal, int line, int sample)
    {
        int width = scene.Size.Width;
        int i = 4 * (horizontal ? line * width + sample : sample * width + line);
        var pixels = scene.LinearExtendedSrgbRgba.AsSpan();
        return ((float)pixels[i], (float)pixels[i + 1], (float)pixels[i + 2], (float)pixels[i + 3]);
    }
}

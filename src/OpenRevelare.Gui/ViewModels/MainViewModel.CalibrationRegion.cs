using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private static readonly (double X, double Y, double W, double H) WholePicture = (0, 0, 1, 1);
    private (double X, double Y, double W, double H)? _rollCalibrationRegion;
    private (double X, double Y, double W, double H)? _frameCalibrationRegion;
    private int? _appliedAutoCalibrationRegionPercent;

    public decimal? AutoCalibrationRegionPercent
    {
        get => _appliedAutoCalibrationRegionPercent ?? Math.Clamp(Settings.Current.AutoCalibrationRegionPercent, 10, 100);
        set
        {
            if (!value.HasValue || HasLongTask) return;
            int percent = (int)Math.Round(Math.Clamp(value.Value, 10, 100));
            if (Settings.Current.AutoCalibrationRegionPercent != percent)
            {
                Settings.Current.AutoCalibrationRegionPercent = percent;
                Settings.Save();
            }
            if (_appliedAutoCalibrationRegionPercent is { } previous && previous != percent && _rollCalibrationRegion is { } region)
            {
                CancelRollAnalysis();
                CommitUndo();
                double scale = (double)percent / previous;
                foreach (var frame in Frames)
                    if (frame.Params.CalibrationRegion is { } tracked)
                        frame.Params.CalibrationRegion = ScaleCalibrationRegion(tracked, scale);
                if (_frameCalibrationRegion is { } current)
                    _frameCalibrationRegion = ScaleCalibrationRegion(current, scale);
                RestoreCalibrationRegion(ScaleCalibrationRegion(region, scale), percent);
                MarkEdit();
                CommitUndo();
            }
            else OnPropertyChanged(nameof(AutoCalibrationRegionPercent));
        }
    }

    private static (double X, double Y, double W, double H) ScaleCalibrationRegion(
        (double X, double Y, double W, double H) region, double scale)
        => (region.X + region.W * (1 - scale) / 2, region.Y + region.H * (1 - scale) / 2,
            region.W * scale, region.H * scale);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleCalibrationRegion))]
    private bool _showCalibrationRegion = true;

    public bool HasCalibrationRegion => _rollCalibrationRegion.HasValue;

    public (double X, double Y, double W, double H)? VisibleCalibrationRegion
    {
        get
        {
            if (!ShowCalibrationRegion || !_paramsLoaded || !HasImage || CurrentCalibrationRegionInFile() is not { } region)
                return null;
            var bounds = _cropEditing ? OrientRect(_previewMargin, BuildParams()) ?? WholePicture : _cropRect ?? WholePicture;
            return IntersectCalibrationRegion(region, bounds) is { } visible ? Relative(visible, bounds) : null;
        }
    }

    internal void SetCalibrationRegion((double X, double Y, double W, double H)? selection)
    {
        if (!_paramsLoaded || !HasImage || HasLongTask) return;
        if (selection == _rollCalibrationRegion && !Frames.Any(frame => frame.Params.CalibrationRegion.HasValue)
            && !_frameCalibrationRegion.HasValue && !_appliedAutoCalibrationRegionPercent.HasValue) return;
        CancelRollAnalysis();
        CommitUndo();
        foreach (var frame in Frames)
        {
            var p = frame.Params;
            p.CalibrationRegion = selection is { } region && p.ManualSplitParentId is not null
                ? Absolute(region, (ReferenceEquals(frame, CurrentFrame) ? _cropRect : p.CropRect) ?? WholePicture)
                : null;
        }
        _frameCalibrationRegion = CurrentFrame?.Params.CalibrationRegion;
        RestoreCalibrationRegion(selection);
        MarkEdit();
        CommitUndo();
        StatusText = Loc.T(selection.HasValue ? "已设置整卷校色区域" : "已清除整卷校色区域");
    }

    private void RestoreCalibrationRegion((double X, double Y, double W, double H)? selection, int? appliedPercent = null)
    {
        _rollCalibrationRegion = selection;
        _appliedAutoCalibrationRegionPercent = selection.HasValue && appliedPercent is >= 10 and <= 100 ? appliedPercent : null;
        OnPropertyChanged(nameof(AutoCalibrationRegionPercent));
        OnPropertyChanged(nameof(HasCalibrationRegion));
        OnPropertyChanged(nameof(VisibleCalibrationRegion));
    }

    private static (double X, double Y, double W, double H)? ReadCalibrationRegion(Project.Data project)
    {
        if (project.Meta.CalibrationRegion is { } shared)
            return IntersectCalibrationRegion(shared, WholePicture);

        foreach (var frame in project.Frames)
        {
            var picture = frame.Params.CropRect ?? WholePicture;
            if (IntersectCalibrationRegion(frame.Params.CalibrationRegion, picture) is { } region)
                return Relative(region, picture);
        }
        return null;
    }

    private void RestoreSplitCalibrationRegions(Project.Data project)
    {
        if (_rollCalibrationRegion is not { } region) return;
        foreach (var frame in project.Frames)
        {
            var p = frame.Params;
            if (p.CalibrationRegion.HasValue || p.ManualSplitParentId is null
                || SplitHistory(p).LastOrDefault()?.Origin is not { } origin) continue;

            // Earlier builds let a missing per-frame region follow the child crop. Recover
            // the original absolute rectangle from the geometry before the first cut.
            var beforeSplit = new FrameParams { QuarterTurns = origin.QuarterTurns, FlipH = origin.FlipH, FlipV = origin.FlipV };
            p.CalibrationRegion = OrientRect(UnorientRect(Absolute(region, origin.Crop ?? WholePicture), beforeSplit), p);
        }
    }

    private static (double X, double Y, double W, double H)? IntersectCalibrationRegion(
        (double X, double Y, double W, double H)? region, (double X, double Y, double W, double H) bounds)
    {
        if (region is not { } r) return null;
        double x = Math.Max(r.X, bounds.X), y = Math.Max(r.Y, bounds.Y);
        double right = Math.Min(r.X + r.W, bounds.X + bounds.W);
        double bottom = Math.Min(r.Y + r.H, bounds.Y + bounds.H);
        return right > x && bottom > y ? (x, y, right - x, bottom - y) : null;
    }

    private static (double X, double Y, double W, double H)? CalibrationCrop(FrameParams p,
        (double X, double Y, double W, double H)? decodeBox)
    {
        var bounds = OrientRect(decodeBox, p) ?? WholePicture;
        return IntersectCalibrationRegion(AppliedCalibrationRegion(p), bounds) is { } region ? Relative(region, bounds) : null;
    }

    private (double X, double Y, double W, double H)? CurrentCalibrationRegionInFile()
        => CalibrationRegionInFile(_frameCalibrationRegion, _cropRect);

    private (double X, double Y, double W, double H)? CalibrationRegionInFile(
        (double X, double Y, double W, double H)? tracked, (double X, double Y, double W, double H)? crop)
        => _rollCalibrationRegion is { } region ? tracked ?? Absolute(region, crop ?? WholePicture) : null;

    private static (double X, double Y, double W, double H)? AppliedCalibrationRegion(FrameParams p)
        => IntersectCalibrationRegion(p.CalibrationRegion, p.CropRect ?? WholePicture);

    private static (double X, double Y, double W, double H)? CalibrationRawCrop(FrameParams p,
        (double X, double Y, double W, double H)? decodeBox)
    {
        var bounds = decodeBox ?? WholePicture;
        var raw = UnorientRect(AppliedCalibrationRegion(p), p);
        return IntersectCalibrationRegion(raw, bounds) is { } region ? Relative(region, bounds) : null;
    }

    private FrameParams CalibrationParams() => SetCalibrationSampling(BuildParams(), _cropRect);

    private FrameParams SetCalibrationSampling(FrameParams p, (double X, double Y, double W, double H)? composition)
    {
        p.CalibrationRegion = CalibrationRegionInFile(p.CalibrationRegion, composition);
        p.CropRect = composition;
        return p;
    }

    private static ImageBuffer CropCalibrationSample(ImageBuffer source, FrameParams p,
        (double X, double Y, double W, double H) crop)
    {
        var image = LensCorrections.ApplyGeometry(source, p);
        image = Geometry.ApplyOrientation(image, p.QuarterTurns, p.FlipH, p.FlipV);
        if (p.Rotation != 0) image = Geometry.ApplyRotation(image, p.Rotation);
        return Geometry.ApplyCrop(image, crop, p.FlipH, p.FlipV);
    }

    private async Task<(double X, double Y, double W, double H)?> EstimateImportedCalibrationRegionAsync(
        RollFrame first, PreviewCache.Entry firstEntry, int switchToken)
    {
        var candidates = new[] { first, Frames[Frames.Count / 2], Frames[^1] }.DistinctBy(frame => frame.Path);
        var pipeline = _colorPipelineVersion;
        var assumption = _tiffInputAssumption;
        foreach (var frame in candidates)
        {
            if (switchToken != _switchToken || _disposed) break;
            try
            {
                var box = SplitCropOf(frame);
                var parameters = ForRegion(frame.Params.Clone(), frame, box);
                var entry = ReferenceEquals(frame, first) ? firstEntry : await PreviewAsync(frame.Path, box, pipeline, assumption);
                var region = await Task.Run(() =>
                {
                    entry.Source?.RequireCurrent();
                    var pixels = FilmAutoCrop.Prepare(Resample.Box(entry.Preview, AnalysisMaxEdge), parameters);
                    if (parameters.CropRect is { } crop)
                        pixels = Geometry.ApplyCrop(pixels, crop, parameters.FlipH, parameters.FlipV);
                    if (FilmAutoCrop.Detect(pixels, straighten: false) is { } detected)
                        return IntersectCalibrationRegion((detected.Image.X, detected.Image.Y, detected.Image.W, detected.Image.H), WholePicture);

                    var working = entry.Working.WithPixels(Resample.Box(entry.Preview, AnalysisMaxEdge));
                    var scene = ConvertPreviewScene(Pipeline.Render(working, parameters, pipeline, ColorManagement));
                    var bands = FilmBaseBandDetector.Detect(scene);
                    var vertical = InnerEdges(false);
                    var horizontal = InnerEdges(true);
                    double width = vertical.End - vertical.Start, height = horizontal.End - horizontal.Start;
                    return width >= .35 && height >= .35 && (width < .995 || height < .995)
                        ? (vertical.Start, horizontal.Start, width, height) : null;

                    (double Start, double End) InnerEdges(bool horizontalAxis)
                    {
                        double start = 0, end = 1;
                        foreach (var band in bands.Where(band => band.Horizontal == horizontalAxis))
                        {
                            if (band.Start == 0) start = Math.Max(start, band.End);
                            if (band.End == 1) end = Math.Min(end, band.Start);
                        }
                        return (start, end);
                    }
                });
                entry.Source?.RequireCurrent();
                if (region is not null) return region;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // A missing or unreadable sample can be replaced by another frame from the roll.
            }
        }
        return null;
    }
}

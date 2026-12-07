using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _autoSplitBatch;

    public bool CanManualSplit => HasImage && !IsBusy && !HasLongTask && CurrentFrame is not null;
    public bool CanSyncManualSplit => CanManualSplit && CurrentFrame?.Params.ManualSplit is not null
        && ManualSplitTargets().Count > 0;

    public string ManualSplitSyncLabel => HasFrameSelection
        ? Loc.F($"同步本帧切分到勾选的 {ManualSplitTargets().Count} 帧")
        : Loc.F($"同步本帧切分到其余 {ManualSplitTargets().Count} 帧");

    private static (double X, double Y, double W, double H) SplitSourceBounds(FrameParams p) =>
        p.CropRect ?? (0, 0, 1, 1);

    private List<RollFrame[]> ManualSplitTargets()
    {
        if (CurrentFrame is not { } current || current.Params.ManualSplit is not { } layout) return [];
        Guid id = layout.SyncedFromId ?? layout.Id;
        bool onlySelected = HasFrameSelection;
        // Group descendants by their first cut. Independent imports or virtual copies that have
        // no cut of their own still count as separate frames even when they share a file path.
        return Frames.GroupBy(frame => SplitHistory(frame.Params).LastOrDefault() is { } root
                ? (Path: frame.Path, Root: (Guid?)root.Id, Unsplit: (RollFrame?)null)
                : (Path: frame.Path, Root: (Guid?)null, Unsplit: (RollFrame?)frame))
            .Where(group => !group.Contains(current) && (!onlySelected || group.Any(frame => frame.IsSelected)))
            .Where(group => !group.First().IsSourceMissing && !group.All(frame =>
                frame.Params.ManualSplit is { Origin.ParentLayout: null } split && (split.SyncedFromId ?? split.Id) == id))
            .Select(group => group.ToArray()).ToList();
    }

    private IEnumerable<RollFrame> AvailableSplitFrames(IEnumerable<RollFrame> candidates)
    {
        // Old projects could keep a source thumbnail next to its pieces. Process the visible
        // pieces in that case so replacing a source can't remove another target mid-operation.
        var applied = Frames.Where(frame => frame.Params.ManualSplitParentId is not null)
            .SelectMany(frame => SplitHistory(frame.Params)).Select(split => split.Id).ToHashSet();
        return candidates.Where(frame => !frame.IsSourceMissing &&
            (frame.Params.ManualSplitParentId is not null || frame.Params.ManualSplit is not { } split || !applied.Contains(split.Id)));
    }

    internal bool CommitManualSplit(RollFrame source, ManualSplitLayout layout)
    {
        if (!CanManualSplit || !_paramsLoaded || !ReferenceEquals(source, CurrentFrame)) return false;
        if (!layout.KeptRegions().Any())
        {
            StatusText = Loc.T("至少保留一个区域才能应用切分。");
            return false;
        }

        CommitLiveParams(source);
        int count = ApplyManualSplit([(source, layout)]);
        StatusText = Loc.F($"已用 {count} 个切分帧替换原帧");
        return true;
    }

    internal void SyncManualSplit()
    {
        if (!CanManualSplit || !_paramsLoaded || CurrentFrame?.Params.ManualSplit is not { } layout) return;
        var targets = ManualSplitTargets();
        if (targets.Count == 0) return;
        var synced = layout with { SyncedFromId = layout.SyncedFromId ?? layout.Id };
        var regions = synced.KeptRegions().ToArray();
        if (regions.Length == 0) return;
        var updates = new List<(RollFrame Source, List<RollFrame> Pieces, RollFrame[] OldPieces)>();
        foreach (var group in targets)
        {
            var representative = group.FirstOrDefault(frame => frame.Params.ManualSplitParentId is null) ?? group[0];
            var parameters = representative.Params;
            if (parameters.ManualSplitParentId is not null && SplitHistory(parameters).LastOrDefault() is { } root)
                parameters = RestoreSplitGeometry(representative, root, group);
            var original = new RollFrame(representative.Path, representative.IsVirtual)
            {
                Params = parameters,
                SourceFingerprint = representative.SourceFingerprint,
            };
            var oldPieces = group.Where(frame => frame.Params.ManualSplitParentId is not null).ToArray();
            var sample = CalibrationRegionInFile(parameters.CalibrationRegion, parameters.CropRect);
            var pieces = BuildSplitPieces(original, synced, regions, oldPieces, sample, preserveExistingCrop: false);
            updates.Add((group[0], pieces, group[1..]));
        }
        int count = ApplySplitReplacements(updates);
        StatusText = Loc.F($"已同步切分到 {targets.Count} 帧，共生成 {count} 个切分帧");
    }

    internal async Task AutoSplitRollAsync()
    {
        if (!CanManualSplit || !_paramsLoaded || IsLibraryMode) return;
        if (RollAnalysisPending || IsAutoCropping)
        {
            StatusText = Loc.T("请等当前识别或分析完成后再运行整卷切分。");
            return;
        }
        var frames = Frames.ToArray();
        var eligible = AvailableSplitFrames(frames).ToArray();
        if (eligible.Length == 0)
        {
            StatusText = Loc.T("本卷没有可切分的帧。");
            return;
        }
        if (!TryBeginLongTask(Loc.T("正在自动切分整卷 …"), out var owner)) return;
        _autoSplitBatch = owner;
        var ct = owner.Token;
        var roll = _roll;
        try
        {
            CommitLiveParams(CurrentFrame);
            int editVersion = _editVersion;
            long projectRevision = _projectRevision;
            var pipeline = _colorPipelineVersion;
            var inputAssumption = _tiffInputAssumption;
            var targets = eligible.Select(frame =>
            {
                var box = SplitCropOf(frame);
                var sample = CalibrationRegionInFile(frame.Params.CalibrationRegion, frame.Params.CropRect);
                return (frame, box, ForRegion(frame.Params.Clone(), frame, box), sample);
            }).ToArray();
            var results = new List<(RollFrame Frame, List<RollFrame> Pieces, SourceStamp? Source)>();
            string? lastFailure = null;
            for (int i = 0; i < targets.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (frame, box, parameters, sample) = targets[i];
                ReportLongTask(Loc.F($"自动切分 {i + 1}/{targets.Length} · {frame.FileName}"));
                try
                {
                    var entry = await PreviewAsync(frame.Path, box, pipeline, inputAssumption).WaitAsync(ct);
                    var pieces = await Task.Run(() =>
                    {
                        entry.Source?.RequireCurrent();
                        var scene = ConvertPreviewScene(Pipeline.Render(entry.Working, parameters, pipeline, ColorManagement));
                        return AutoSplitFrame(frame, scene, sample, ct);
                    }, ct);
                    if (pieces.Count > 1 || !ReferenceEquals(pieces[0], frame)) results.Add((frame, pieces, entry.Source));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastFailure = $"{frame.FileName} · {ex.Message}"; }
            }

            ct.ThrowIfCancellationRequested();
            if (_disposed || !ReferenceEquals(_roll, roll) || IsLibraryMode) return;
            if (editVersion != _editVersion || projectRevision != _projectRevision || !frames.SequenceEqual(Frames))
            {
                StatusText = Loc.T("处理期间底片设置已改变，整卷切分结果未应用。");
                return;
            }
            results.RemoveAll(result => result.Source is { IsCurrent: false });
            _autoSplitBatch = null;
            int count = ApplySplitReplacements(results.Select(result => (result.Frame, result.Pieces, Array.Empty<RollFrame>())).ToArray());
            string summary = Loc.F($"整卷切分完成：已切分 {results.Count} 帧，生成 {count} 张照片，保留 {frames.Length - results.Count} 帧原样。");
            StatusText = lastFailure is null ? summary : $"{summary} {lastFailure}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed && ReferenceEquals(_roll, roll)) StatusText = Loc.T("已取消整卷切分。");
        }
        catch (Exception ex) { StatusText = Loc.F($"整卷切分失败：{ex.Message}"); }
        finally
        {
            _autoSplitBatch = null;
            EndLongTask(owner);
        }
    }

    private static List<RollFrame> AutoSplitFrame(RollFrame frame, PresentationScene scene,
        (double X, double Y, double W, double H)? sample, CancellationToken ct)
    {
        var whole = new PixelRect(0, 0, scene.Size.Width, scene.Size.Height);
        var pending = new Stack<(RollFrame Frame, PixelRect Bounds)>();
        var kept = new List<RollFrame>();
        pending.Push((frame, whole));
        while (pending.TryPop(out var candidate))
        {
            ct.ThrowIfCancellationRequested();
            var (current, bounds) = candidate;
            var picture = bounds == whole ? scene : CropSplitScene(scene, bounds);
            var bands = FilmBaseBandDetector.Detect(picture);
            if (bands.Count == 0)
            {
                kept.Add(current);
                continue;
            }

            var draft = new ManualSplitDraft(picture, null);
            draft.AddFilmBaseBands(bands);
            var layout = draft.ToLayout();
            var regions = draft.HasLines ? layout.KeptRegions().ToArray() : [];
            var pixels = regions.Select(region => Geometry.CropPixelBounds(bounds.Width, bounds.Height, region, false, false)).ToArray();
            // A rounded cut must keep at least one nonempty, strictly smaller picture.
            if (pixels.Length == 0 || pixels.Any(p => p.X1 <= p.X0 || p.Y1 <= p.Y0
                || (p.X1 - p.X0 == bounds.Width && p.Y1 - p.Y0 == bounds.Height)))
            {
                kept.Add(current);
                continue;
            }

            var pieces = BuildSplitPieces(current, layout, regions, [], sample);
            // Use the same row-major order as the manual cut, even when a piece splits again.
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                var (x0, y0, x1, y1) = pixels[i];
                pending.Push((pieces[i], new PixelRect(bounds.X + x0, bounds.Y + y0, x1 - x0, y1 - y0)));
            }
        }
        return kept;
    }

    private static PresentationScene CropSplitScene(PresentationScene scene, PixelRect bounds)
    {
        int stride = bounds.Width * 4;
        var pixels = new Half[stride * bounds.Height];
        var source = scene.LinearExtendedSrgbRgba.AsSpan();
        for (int y = 0; y < bounds.Height; y++)
        {
            int offset = ((bounds.Y + y) * scene.Size.Width + bounds.X) * 4;
            source.Slice(offset, stride).CopyTo(pixels.AsSpan(y * stride));
        }
        return new PresentationScene(pixels, new PixelSize(bounds.Width, bounds.Height), scene.ReferenceWhiteScale);
    }

    internal void ClearManualSplit()
    {
        if (!CanManualSplit || !_paramsLoaded || CurrentFrame is not { } current) return;
        Guid? id = current.Params.ManualSplitParentId ?? current.Params.ManualSplit?.Id;
        if (id is null) return;
        var group = Frames.Where(frame => string.Equals(frame.Path, current.Path, StringComparison.OrdinalIgnoreCase)
            && IsFromSplit(frame.Params, id.Value)).ToArray();
        var original = group.FirstOrDefault(frame => frame.Params.ManualSplitParentId is null);
        CommitLiveParams(current);
        var restored = original is null && current.Params.ManualSplit is { } layout
            ? RestoreSplitGeometry(current, layout, group) : (original ?? current).Params.Clone();
        restored.ManualSplit = current.Params.ManualSplit?.Origin?.ParentLayout;
        restored.ManualSplitParentId = current.Params.ManualSplit?.Origin?.ParentId;
        var replacement = new RollFrame(current.Path, (original ?? current).IsVirtual)
        {
            Params = restored,
            SourceFingerprint = current.SourceFingerprint,
        };

        BeginStructuralEdit();
        _thumbCts?.Cancel();
        _warmCts?.Cancel();
        CancelRollAnalysis();
        _reordering = true;
        try
        {
            int first = Frames.IndexOf(group[0]);
            foreach (RollFrame piece in group)
            {
                SetThumbnail(piece, null);
                Frames.Remove(piece);
            }
            Frames.Insert(first, replacement);
            CurrentFrame = null;
        }
        finally { _reordering = false; }
        _prevFrame = null;
        _paramsLoaded = false;
        RefreshSplitPaths();
        CurrentFrame = replacement;
        ResetUndoAfterStructural();
        NotifyRollBroadcastHints();
        RestartThumbnails();
        StatusText = Loc.T("已清除本帧切分");
    }

    private static IEnumerable<ManualSplitLayout> SplitHistory(FrameParams parameters)
    {
        for (var split = parameters.ManualSplit; split is not null; split = split.Origin?.ParentLayout)
            yield return split;
    }

    private static bool IsFromSplit(FrameParams parameters, Guid id)
    {
        if (parameters.ManualSplitParentId == id) return true;
        return SplitHistory(parameters).Any(split => split.Id == id);
    }

    private FrameParams RestoreSplitGeometry(RollFrame piece, ManualSplitLayout layout, RollFrame[] group)
    {
        var p = piece.Params;
        var restored = p.Clone();
        if (layout.Origin is { } origin)
        {
            restored.CropRect = origin.Crop;
            restored.QuarterTurns = origin.QuarterTurns;
            restored.FlipH = origin.FlipH;
            restored.FlipV = origin.FlipV;
            restored.Rotation = origin.Rotation;
        }
        else
        {
            // Old projects stored just the cells. Recover the pre-cut crop when those cells
            // identify it uniquely; a missing crop lets the original scan fill the preview.
            restored.CropRect = RecoverSplitSourceCrop(p, layout, group);
        }
        restored.CalibrationRegion = OrientRect(UnorientRect(p.CalibrationRegion, p), restored);
        restored.SplitCell = layout.Origin?.Cell;
        restored.ManualSplit = layout.Origin?.ParentLayout;
        restored.ManualSplitParentId = layout.Origin?.ParentId;
        return restored;
    }

    private static (double X, double Y, double W, double H)? RecoverSplitSourceCrop(FrameParams parameters,
        ManualSplitLayout layout, RollFrame[] group)
    {
        var cells = group.Where(frame => frame.Params.ManualSplitParentId == layout.Id && frame.Params.SplitCell.HasValue)
            .Select(frame => OrientRect(frame.Params.SplitCell, parameters)!.Value).Distinct().ToArray();
        if (cells.Length == 0) return null;
        var regions = layout.KeptRegions().ToArray();
        var first = cells[0];
        (double X, double Y, double W, double H)? recovered = null;
        foreach (var region in regions)
        {
            double w = first.W / region.W, h = first.H / region.H;
            var crop = (X: first.X - w * region.X, Y: first.Y - h * region.Y, W: w, H: h);
            const double epsilon = 1e-8;
            if (crop.X < -epsilon || crop.Y < -epsilon || crop.X + w > 1 + epsilon || crop.Y + h > 1 + epsilon) continue;
            var projected = regions.Select(r => Absolute(r, crop)).ToArray();
            if (!cells.All(cell => projected.Any(p => Near(p, cell)))) continue;
            if (recovered is { } previous && !Near(previous, crop)) return null;
            recovered = crop;
        }
        return recovered;

        static bool Near((double X, double Y, double W, double H) a, (double X, double Y, double W, double H) b) =>
            Math.Abs(a.X - b.X) < 1e-8 && Math.Abs(a.Y - b.Y) < 1e-8
            && Math.Abs(a.W - b.W) < 1e-8 && Math.Abs(a.H - b.H) < 1e-8;
    }

    private int ApplyManualSplit(IReadOnlyList<(RollFrame Frame, ManualSplitLayout Layout)> targets)
    {
        var updates = new List<(RollFrame Source, List<RollFrame> Pieces, RollFrame[] OldPieces)>();
        foreach (var (target, layout) in targets)
        {
            var regions = layout.KeptRegions().ToArray();
            if (regions.Length == 0) continue;
            // Projects from the previous implementation may still include the original plus
            // earlier pieces. Reuse their adjustments for unchanged regions when replacing it.
            var previous = target.Params.ManualSplitParentId is null ? target.Params.ManualSplit : null;
            var oldPieces = previous is not null
                ? Frames.Where(frame => frame.Params.ManualSplitParentId == previous.Id).ToArray() : [];
            var sample = CalibrationRegionInFile(target.Params.CalibrationRegion, target.Params.CropRect);
            updates.Add((target, BuildSplitPieces(target, layout, regions, oldPieces, sample), oldPieces));
        }
        return ApplySplitReplacements(updates);
    }

    private static List<RollFrame> BuildSplitPieces(RollFrame target, ManualSplitLayout layout,
        IReadOnlyList<(double X, double Y, double W, double H)> regions, RollFrame[] oldPieces,
        (double X, double Y, double W, double H)? sample, bool preserveExistingCrop = true)
    {
        var p = target.Params;
        var next = layout with
        {
            Id = Guid.NewGuid(),
            Origin = new ManualSplitOrigin(p.CropRect, p.SplitCell, p.QuarterTurns, p.FlipH, p.FlipV, p.Rotation,
                p.ManualSplitParentId, p.ManualSplitParentId is not null ? p.ManualSplit : null),
        };
        var pieces = new List<RollFrame>(regions.Count);
        var bounds = SplitSourceBounds(p);
        foreach (var region in regions)
        {
            var crop = Absolute(region, bounds);
            var cell = UnorientRect(crop, p);
            RollFrame? existing = oldPieces.FirstOrDefault(frame => frame.Params.SplitCell == cell && (preserveExistingCrop
                || (frame.Params.CropRect == crop && frame.Params.QuarterTurns == p.QuarterTurns
                    && frame.Params.FlipH == p.FlipH && frame.Params.FlipV == p.FlipV && frame.Params.Rotation == p.Rotation)));
            var parameters = (existing ?? target).Params.Clone();
            parameters.CalibrationRegion = existing?.Params.CalibrationRegion ?? sample;
            if (existing is null)
            {
                parameters.CropRect = crop;
                parameters.SplitCell = cell;
                parameters.AutoCropRecovery = null;
                parameters.AutoCropReviewReason = "";
            }
            parameters.ManualSplit = next;
            parameters.ManualSplitParentId = next.Id;
            pieces.Add(new RollFrame(target.Path, target.IsVirtual)
            {
                Params = parameters,
                SourceFingerprint = target.SourceFingerprint,
            });
        }
        return pieces;
    }

    private int ApplySplitReplacements(IReadOnlyList<(RollFrame Source, List<RollFrame> Pieces, RollFrame[] OldPieces)> updates)
    {
        if (updates.Count == 0) return 0;
        BeginStructuralEdit();
        _thumbCts?.Cancel();
        _warmCts?.Cancel();
        CancelRollAnalysis();
        RollFrame? current = CurrentFrame;
        RollFrame? selected = current;
        _reordering = true;
        try
        {
            foreach (var (source, pieces, oldPieces) in updates)
            {
                if (current is not null && (ReferenceEquals(source, current) || oldPieces.Contains(current)))
                    selected = pieces[0];
                foreach (RollFrame old in oldPieces)
                {
                    SetThumbnail(old, null);
                    Frames.Remove(old);
                }
                int index = Frames.IndexOf(source);
                SetThumbnail(source, null);
                Frames[index++] = pieces[0];
                foreach (RollFrame piece in pieces.Skip(1)) Frames.Insert(index++, piece);
            }
            CurrentFrame = ReferenceEquals(selected, current) ? current : null;
        }
        finally { _reordering = false; }
        _prevFrame = CurrentFrame;
        if (!ReferenceEquals(selected, current)) _paramsLoaded = false;
        RefreshSplitPaths();
        CurrentFrame = selected;
        ResetUndoAfterStructural();
        NotifyRollBroadcastHints();
        RestartThumbnails();
        return updates.Sum(update => update.Pieces.Count);
    }
}

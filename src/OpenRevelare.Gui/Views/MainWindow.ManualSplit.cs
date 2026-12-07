using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using OpenRevelare.Gui.Models;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private const string SplitHint = "连续点击放线，Shift 切换方向，拖动调整，双击删线。鼠标悬停时按 Control 切换保留。回车应用，Esc 取消。";
    private static readonly Color SplitLineColor = Color.FromRgb(255, 70, 70);
    private static readonly Color SplitMaskColor = Color.FromArgb(26, 255, 0, 0);
    private static readonly Cursor SplitMoveHorizontal = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor SplitMoveVertical = new(StandardCursorType.SizeNorthSouth);
    private ManualSplitDraft? _manualSplit;
    private RollFrame? _manualSplitFrame;
    private bool? _splitPlacementHorizontal;
    private double? _splitHover;
    private ManualSplitDraft.Line? _splitDragging;
    private double _splitDragOffset;
    private Point? _splitPointer;
    private readonly HashSet<Key> _splitShortcutKeys = [];
    private int? _splitControlRegion;
    private long _splitStartRequest;

    private async void OnManualSplitClick(object? sender, RoutedEventArgs e)
    {
        if (!await EnsureManualSplitDraft()) return;
        SetSplitPlacement(_splitPlacementHorizontal.HasValue ? null : false);
        FocusManualSplit();
    }

    private async Task<bool> EnsureManualSplitDraft()
    {
        if (Vm is not { CanManualSplit: true, CurrentFrame: { } frame } vm) return false;
        if (_mode != SampleMode.ManualSplit)
        {
            if (_mode != SampleMode.None) ExitMode();
            long request = ++_splitStartRequest;
            await vm.ScheduledRenderTask;
            if (request != _splitStartRequest || _mode != SampleMode.None || !ReferenceEquals(Vm, vm)
                || !ReferenceEquals(frame, vm.CurrentFrame) || !vm.CanManualSplit || vm.IsLibraryMode
                || vm.PreviewScene is not { } scene) return false;
            EnterMode(SampleMode.ManualSplit, Loc.T(SplitHint), useNegative: false);
            _manualSplit = new ManualSplitDraft(scene,
                frame.Params.ManualSplitParentId is null ? frame.Params.ManualSplit : null);
            _manualSplitFrame = frame;
        }
        return _manualSplit is not null;
    }

    private void FocusManualSplit()
    {
        Overlay.Focusable = true;
        Overlay.Focus();
    }

    private async void OnAutoManualSplitClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanManualSplit: true } vm) return;
        if (ViewNegBtn.IsChecked == true) ToggleNegative();
        if (!await EnsureManualSplitDraft() || _manualSplit is not { } draft || vm.PreviewScene is not { } scene) return;
        var bands = FilmBaseBandDetector.Detect(scene);
        if (bands.Count > 0)
        {
            draft.SetScene(scene);
            draft.AddFilmBaseBands(bands);
        }
        SetSplitPlacement(_splitPlacementHorizontal ?? false);
        FocusManualSplit();
        vm.StatusText = bands.Count == 0
            ? Loc.T("未识别到片基或扫描边框，可手动放置切分线。")
            : Loc.T("已沿检测到的边界放线，按回车应用切分。");
    }

    private async void OnAutoSplitRollClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanManualSplit: true } vm) return;
        if (_mode != SampleMode.None) ExitMode();
        else _splitStartRequest++;
        await vm.AutoSplitRollAsync();
    }

    private void OnClearManualSplitClick(object? sender, RoutedEventArgs e)
    {
        if (_mode == SampleMode.ManualSplit) ExitMode();
        else _splitStartRequest++;
        Vm?.ClearManualSplit();
    }

    private void SetSplitPlacement(bool? horizontal)
    {
        _splitPlacementHorizontal = horizontal;
        _splitHover = null;
        ManualSplitBtn.IsChecked = horizontal.HasValue;
        Overlay.Cursor = horizontal.HasValue ? CropCross : Cursor.Default;
        if (_splitPointer is { } point) MoveManualSplit(point);
        RenderManualSplit();
    }

    private void OnSyncManualSplitClick(object? sender, RoutedEventArgs e)
    {
        if (_mode == SampleMode.ManualSplit) return;
        Vm?.SyncManualSplit();
    }

    private bool CommitManualSplit()
    {
        if (_manualSplit is not { HasLines: true } draft || _manualSplitFrame is not { } frame || Vm is not { } vm)
        {
            if (Vm is { } editor) editor.StatusText = Loc.T("请先放置至少一条切分线。");
            return false;
        }
        if (!vm.CommitManualSplit(frame, draft.ToLayout())) return false;
        if (_mode == SampleMode.ManualSplit) ExitMode();
        return true;
    }

    private void CloseManualSplit()
    {
        _splitStartRequest++;
        if (_manualSplit is null) return;
        _manualSplit = null;
        _manualSplitFrame = null;
        _splitDragging = null;
        _splitPlacementHorizontal = null;
        _splitHover = null;
        _splitPointer = null;
        ResetSplitShortcuts();
        ManualSplitBtn.IsChecked = false;
        RenderManualSplit();
    }

    private bool HandleSplitShortcut(KeyEventArgs e)
    {
        if (_manualSplit is not { } draft
            || e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl)) return false;
        if (!_splitShortcutKeys.Add(e.Key)) return true;

        if (e.Key is Key.LeftShift or Key.RightShift)
        {
            if (_splitDragging is null) SetSplitPlacement(_splitPlacementHorizontal != true);
        }
        else if (_splitDragging is null && _splitPointer is { } point && LetterboxRect() is { } box
                 && box.Contains(point) && NormFromOverlay(point) is { } normal)
        {
            ToggleControlRegion(draft, normal);
        }
        return true;
    }

    private void ToggleControlRegion(ManualSplitDraft draft, Point normal)
    {
        if (!draft.HasLines) return;
        int index = draft.RegionIndex(normal.X, normal.Y);
        if (_splitControlRegion == index) return;
        _splitControlRegion = index;
        draft.ToggleRegion(index);
        RenderManualSplit();
    }

    private void ResetSplitShortcuts()
    {
        _splitShortcutKeys.Clear();
        _splitControlRegion = null;
    }

    private void RefreshManualSplitScene()
    {
        if (_manualSplit is not { } draft || Vm?.PreviewScene is not { } scene) return;
        draft.SetScene(scene);
        RenderManualSplit();
    }

    private ManualSplitDraft.Line? HitManualSplitLine(Point point, Rect box)
    {
        const double PickRadius = 7;
        if (_manualSplit is not { } draft || !box.Contains(point)) return null;
        ManualSplitDraft.Line? nearest = null;
        double distance = PickRadius / _zoom;
        for (int i = 0; i < draft.Horizontal.Count; i++)
        {
            double delta = Math.Abs(box.Y + draft.Horizontal[i] * box.Height - point.Y);
            if (delta > distance) continue;
            nearest = new ManualSplitDraft.Line(true, i);
            distance = delta;
        }
        for (int i = 0; i < draft.Vertical.Count; i++)
        {
            double delta = Math.Abs(box.X + draft.Vertical[i] * box.Width - point.X);
            if (delta >= distance) continue;
            nearest = new ManualSplitDraft.Line(false, i);
            distance = delta;
        }
        return nearest;
    }

    private void PressManualSplit(PointerPressedEventArgs e)
    {
        Point pointer = e.GetPosition(Overlay);
        if (_manualSplit is not { } draft || LetterboxRect() is not { } box || !box.Contains(pointer)
            || NormFromOverlay(pointer) is not { } normal) return;
        Overlay.Focus();
        e.Handled = true;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ToggleControlRegion(draft, normal);
            return;
        }
        if (HitManualSplitLine(pointer, box) is { } line)
        {
            _splitHover = null;
            if (e.ClickCount == 2)
            {
                draft.RemoveLine(line);
                _splitDragging = null;
                ReleaseOverlayPointer();
            }
            else
            {
                _splitDragging = line;
                _splitDragOffset = line.Horizontal ? draft.Horizontal[line.Index] - normal.Y
                    : draft.Vertical[line.Index] - normal.X;
                CaptureOverlayPointer(e.Pointer);
            }
        }
        else if (_splitPlacementHorizontal is { } horizontal)
        {
            if (e.ClickCount != 2) draft.AddLine(horizontal, horizontal ? normal.Y : normal.X);
            _splitHover = null;
        }
        else draft.ToggleRegion(draft.RegionIndex(normal.X, normal.Y));
        RenderManualSplit();
    }

    private void MoveManualSplit(Point pointer)
    {
        _splitPointer = pointer;
        if (_manualSplit is not { } draft || LetterboxRect() is not { } box
            || NormFromOverlay(pointer) is not { } normal) return;
        var handle = _splitDragging ?? HitManualSplitLine(pointer, box);
        if (_splitDragging is { } line) draft.MoveLine(line, (line.Horizontal ? normal.Y : normal.X) + _splitDragOffset);
        double? hover = handle is null && box.Contains(pointer) && _splitPlacementHorizontal is { } horizontal
            ? horizontal ? normal.Y : normal.X : null;
        Cursor cursor = handle is { } hit ? hit.Horizontal ? SplitMoveVertical : SplitMoveHorizontal
            : _splitPlacementHorizontal.HasValue ? CropCross : Cursor.Default;
        if (!ReferenceEquals(Overlay.Cursor, cursor)) Overlay.Cursor = cursor;
        if (_splitDragging is null && hover == _splitHover) return;
        _splitHover = hover;
        RenderManualSplit();
    }

    private IEnumerable<(bool Horizontal, double Position)> ManualSplitLines()
    {
        if (_manualSplit is not { } draft) yield break;
        foreach (double y in draft.Horizontal) yield return (true, y);
        foreach (double x in draft.Vertical) yield return (false, x);
        if (_splitPlacementHorizontal is { } horizontal && _splitHover is { } position)
            yield return (horizontal, position);
    }

    private void RenderManualSplit()
    {
        if (_manualSplit is null && ManualSplitLayer.Children.Count == 0) return;
        ManualSplitLayer.Children.Clear();
        if (_manualSplit is { } draft && LetterboxRect() is { } box)
        {
            Color backdrop = ParseViewerBackground();
            var fade = new SolidColorBrush(Color.FromArgb(230, backdrop.R, backdrop.G, backdrop.B));
            var red = new SolidColorBrush(SplitMaskColor);
            foreach (var region in draft.Regions.Where(region => region.Discarded))
            {
                AddMask(fade, region);
                AddMask(red, region);
            }
            var stroke = new SolidColorBrush(SplitLineColor);
            var dash = new AvaloniaList<double> { 4, 3 };
            foreach (var (horizontal, position) in ManualSplitLines())
            {
                double x = box.X + box.Width * position, y = box.Y + box.Height * position;
                ManualSplitLayer.Children.Add(new Line
                {
                    StartPoint = horizontal ? new Point(box.X, y) : new Point(x, box.Y),
                    EndPoint = horizontal ? new Point(box.Right, y) : new Point(x, box.Bottom),
                    Stroke = stroke,
                    StrokeThickness = 1.5 / _zoom,
                    StrokeDashArray = dash,
                });
            }

            void AddMask(IBrush brush, ManualSplitDraft.Region region)
            {
                var shade = new Rectangle { Width = region.W * box.Width, Height = region.H * box.Height, Fill = brush };
                Canvas.SetLeft(shade, box.X + region.X * box.Width);
                Canvas.SetTop(shade, box.Y + region.Y * box.Height);
                ManualSplitLayer.Children.Add(shade);
            }
        }
        QueueWindowsPresentation();
    }

    private void AddManualSplitPrimitives(List<PresentationRasterPrimitive> primitives,
        PreviewViewportGeometry geometry, Color backdrop, double renderScaling)
    {
        if (_manualSplit is not { } draft) return;
        var fade = SrgbPremultiplied(Color.FromArgb(230, backdrop.R, backdrop.G, backdrop.B));
        var red = SrgbPremultiplied(SplitMaskColor);
        foreach (var region in draft.Regions.Where(region => region.Discarded))
        {
            var rect = geometry.NormalizedToPhysical(new PreviewRect(region.X, region.Y, region.W, region.H));
            primitives.Add(new PresentationSolidRect(rect, fade));
            primitives.Add(new PresentationSolidRect(rect, red));
        }

        PreviewRect image = geometry.DisplayedImagePhysical;
        var lineColor = SrgbPremultiplied(SplitLineColor);
        double stroke = 1.5 * renderScaling, dash = 6 * renderScaling, period = 10.5 * renderScaling;
        foreach (var (horizontal, position) in ManualSplitLines())
        {
            double fixedAxis = horizontal ? image.Y + image.Height * position : image.X + image.Width * position;
            double fixedLimit = horizontal ? geometry.ViewportPhysicalSize.Height : geometry.ViewportPhysicalSize.Width;
            if (fixedAxis < 0 || fixedAxis > fixedLimit) continue;
            double start = horizontal ? image.X : image.Y;
            double end = Math.Min(horizontal ? image.Right : image.Bottom,
                horizontal ? geometry.ViewportPhysicalSize.Width : geometry.ViewportPhysicalSize.Height);
            if (start < 0) start -= Math.Floor(start / period) * period + period;
            for (double next = start; next < end; next += period)
            {
                double from = Math.Max(0, next), to = Math.Min(end, next + dash);
                if (to <= from) continue;
                primitives.Add(new PresentationLine(
                    horizontal ? new PreviewPoint(from, fixedAxis) : new PreviewPoint(fixedAxis, from),
                    horizontal ? new PreviewPoint(to, fixedAxis) : new PreviewPoint(fixedAxis, to),
                    stroke, lineColor));
            }
        }
    }
}

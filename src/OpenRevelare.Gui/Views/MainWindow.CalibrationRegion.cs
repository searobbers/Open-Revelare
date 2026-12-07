using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Presentation;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private (string Handle, Point Start, Rect Bounds, RollFrame Frame)? _calibrationResize;
    private (double X, double Y, double W, double H)? _calibrationResizeDraft;

    private (double X, double Y, double W, double H)? CalibrationOutlineRegion =>
        Vm?.VisibleCalibrationRegion is { } region ? _calibrationResizeDraft ?? region : null;

    private string? CalibrationHitHandle(Point pointer) =>
        Vm is { IsBusy: false, HasLongTask: false, IsLibraryMode: false, VisibleCalibrationRegion: { } region }
            ? HitFrameHandle(pointer, region, allowMove: false) : null;

    private bool BeginCalibrationResize(PointerPressedEventArgs e)
    {
        Point pointer = e.GetPosition(Overlay);
        if (CalibrationHitHandle(pointer) is not { } handle || NormFromOverlay(pointer) is not { } start
            || Vm is not { VisibleCalibrationRegion: { } region, CurrentFrame: { } frame }) return false;
        _calibrationResize = (handle, start, new Rect(region.X, region.Y, region.W, region.H), frame);
        Overlay.Focusable = true;
        Overlay.Focus();
        CaptureOverlayPointer(e.Pointer);
        Overlay.Cursor = CropCursorFor(handle);
        e.Handled = true;
        return true;
    }

    private void ResizeCalibrationRegion(Point pointer)
    {
        if (_calibrationResize is not { } drag || NormFromOverlay(pointer) is not { } position) return;
        var (handle, start, box, _) = drag;
        double dx = position.X - start.X, dy = position.Y - start.Y;
        double minWidth = Math.Min(.01, box.Width), minHeight = Math.Min(.01, box.Height);
        double left = handle.Contains('l') ? Math.Clamp(box.X + dx, 0, Math.Max(0, box.Right - minWidth)) : box.X;
        double right = handle.Contains('r') ? Math.Clamp(box.Right + dx, Math.Min(1, box.X + minWidth), 1) : box.Right;
        double top = handle.Contains('t') ? Math.Clamp(box.Y + dy, 0, Math.Max(0, box.Bottom - minHeight)) : box.Y;
        double bottom = handle.Contains('b') ? Math.Clamp(box.Bottom + dy, Math.Min(1, box.Y + minHeight), 1) : box.Bottom;
        if (left == box.X && right == box.Right && top == box.Y && bottom == box.Bottom)
            _calibrationResizeDraft = null;
        else _calibrationResizeDraft = (left, top, right - left, bottom - top);
        RenderCalibrationRegion();
    }

    private void EndCalibrationResize(bool commit = false)
    {
        if (_calibrationResize is not { } drag) return;
        var draft = _calibrationResizeDraft;
        _calibrationResize = null;
        _calibrationResizeDraft = null;
        if (commit && draft is { } region && Vm is { ShowCalibrationRegion: true } vm
            && ReferenceEquals(drag.Frame, vm.CurrentFrame)) vm.SetCalibrationRegion(region);
        RenderCalibrationRegion();
    }

    private async void OnCalibrationRegionClick(object? sender, RoutedEventArgs e)
    {
        if (_mode == SampleMode.Crop && Vm is { } vm)
        {
            var frame = vm.CurrentFrame;
            ExitMode();
            await vm.ScheduledRenderTask;
            if (_mode != SampleMode.None || !ReferenceEquals(frame, vm.CurrentFrame) || vm.IsLibraryMode) return;
            sender = null;
        }
        ToggleSampling(sender, SampleMode.CalibrationRegion, Loc.T("拖动框选校色区域"), useNegative: false);
    }

    private void OnClearCalibrationRegionClick(object? sender, RoutedEventArgs e)
    {
        if (_mode == SampleMode.CalibrationRegion) ExitMode();
        Vm?.SetCalibrationRegion(null);
    }

    private void RenderCalibrationRegion()
    {
        if (CalibrationOutlineRegion is { } region && LetterboxRect() is { } box)
        {
            CalibrationRegionFrame.Width = region.W * box.Width;
            CalibrationRegionFrame.Height = region.H * box.Height;
            Canvas.SetLeft(CalibrationRegionFrame, box.X + region.X * box.Width);
            Canvas.SetTop(CalibrationRegionFrame, box.Y + region.Y * box.Height);
            CalibrationRegionFrame.StrokeThickness = PreviewOverlayStyle.FrameStrokeThickness / _zoom;
            CalibrationRegionFrame.IsVisible = true;
        }
        else CalibrationRegionFrame.IsVisible = false;
        QueueWindowsPresentation();
    }

    private void AddCalibrationRegionPrimitives(List<PresentationRasterPrimitive> primitives,
        PreviewViewportGeometry geometry, double renderScaling)
    {
        if (CalibrationOutlineRegion is not { } region) return;
        var box = geometry.NormalizedToPhysical(new PreviewRect(region.X, region.Y, region.W, region.H));
        AddDashedCalibrationOutline(primitives, box, geometry.ViewportPhysicalSize, renderScaling);
    }

    private static void AddDashedCalibrationOutline(List<PresentationRasterPrimitive> primitives,
        PreviewRect box, OpenRevelare.Presentation.PixelSize viewport, double renderScaling)
    {
        var color = SrgbPremultiplied(PreviewOverlayStyle.CalibrationRegion);
        double stroke = PreviewOverlayStyle.FrameStrokeThickness * renderScaling;
        double dash = PreviewOverlayStyle.CalibrationRegionDash[0] * stroke;
        double period = dash + PreviewOverlayStyle.CalibrationRegionDash[1] * stroke;
        AddEdge(box.X, box.Right, box.Y, horizontal: true);
        AddEdge(box.X, box.Right, box.Bottom, horizontal: true);
        AddEdge(box.Y, box.Bottom, box.X, horizontal: false);
        AddEdge(box.Y, box.Bottom, box.Right, horizontal: false);

        void AddEdge(double start, double end, double axis, bool horizontal)
        {
            if (axis < 0 || axis > (horizontal ? viewport.Height : viewport.Width)) return;
            if (start < 0) start += Math.Floor(-start / period) * period;
            end = Math.Min(end, horizontal ? viewport.Width : viewport.Height);
            for (double next = start; next < end; next += period)
            {
                double from = Math.Max(0, next), to = Math.Min(end, next + dash);
                if (to <= from) continue;
                primitives.Add(new PresentationLine(
                    horizontal ? new PreviewPoint(from, axis) : new PreviewPoint(axis, from),
                    horizontal ? new PreviewPoint(to, axis) : new PreviewPoint(axis, to), stroke, color));
            }
        }
    }
}

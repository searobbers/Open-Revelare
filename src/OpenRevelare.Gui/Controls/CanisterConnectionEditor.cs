using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

internal sealed class CanisterConnectionEditor : Control
{
    private const double HitDistance = 8;
    private static readonly Pen GuideShadow = new(Brushes.Black, 3);
    private static readonly Pen Guide = new(new SolidColorBrush(Color.Parse("#FFC267")), 1.5, DashStyle.Dash);
    private enum GuideLine { Seam, Top, Bottom }
    private readonly RollCanisterPreview _canister;
    private IPointer? _drag;
    private GuideLine _activeGuide = GuideLine.Top;
    private double _grabOffset;

    internal FilmConnectionGuides Connection { get; private set; }

    internal CanisterConnectionEditor(RollCanisterPreview canister, FilmConnectionGuides connection)
    {
        _canister = canister;
        Connection = connection;
        Focusable = true;
        AutomationProperties.SetName(this, Loc.T("定位胶片接口"));
    }

    private Rect CanisterBounds => _canister.ArtworkBounds(new Rect(38, (Bounds.Height - 226) / 2, 122, 226));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        Rect box = CanisterBounds;
        if (box.Width <= 0 || box.Height <= 0) return;
        Point top = Connection.TopIn(box);
        double filmHeight = Connection.HeightIn(box);
        Point bottom = top + new Vector(0, filmHeight);
        _canister.Draw(context, box);
        FilmIndexCover.DrawConnectionSample(context, top, filmHeight);
        DrawGuides(GuideShadow);
        DrawGuides(Guide);
        context.DrawEllipse(Guide.Brush, GuideShadow, top, 4, 4);
        context.DrawEllipse(Guide.Brush, GuideShadow, bottom, 4, 4);

        void DrawGuides(Pen pen)
        {
            context.DrawLine(pen, new Point(box.X, top.Y), new Point(box.Right, top.Y));
            context.DrawLine(pen, new Point(box.X, bottom.Y), new Point(box.Right, bottom.Y));
            context.DrawLine(pen, new Point(top.X, box.Y), new Point(top.X, box.Bottom));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Point position = e.GetPosition(this);
        Rect box = CanisterBounds;
        if (_drag is not null || box.Width <= 0 || !box.Inflate(HitDistance).Contains(position)
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        Focus();
        Point top = Connection.TopIn(box);
        double offsetX = position.X - top.X;
        double offsetTop = position.Y - top.Y;
        double offsetBottom = offsetTop - Connection.HeightIn(box);
        _activeGuide = Math.Abs(offsetX) < Math.Min(Math.Abs(offsetTop), Math.Abs(offsetBottom)) ? GuideLine.Seam
            : Math.Abs(offsetTop) <= Math.Abs(offsetBottom) ? GuideLine.Top : GuideLine.Bottom;
        double offset = _activeGuide switch { GuideLine.Seam => offsetX, GuideLine.Top => offsetTop, _ => offsetBottom };
        _grabOffset = Math.Abs(offset) <= HitDistance ? offset : 0;

        _drag = e.Pointer;
        _drag.Capture(this);
        MoveConnection(position);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag != e.Pointer) return;
        MoveConnection(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        MoveConnection(e.GetPosition(this));
        _drag.Capture(null);
        _drag = null;
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag == e.Pointer) _drag = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .05 : .01;
        switch (e.Key)
        {
            case Key.Left: MoveGuide(GuideLine.Seam, Connection.X - step); break;
            case Key.Right: MoveGuide(GuideLine.Seam, Connection.X + step); break;
            case Key.Up:
            case Key.Down:
                double delta = e.Key == Key.Up ? -step : step;
                if (_activeGuide == GuideLine.Bottom) MoveGuide(GuideLine.Bottom, Connection.Bottom + delta);
                else MoveGuide(GuideLine.Top, Connection.Top + delta);
                break;
            default: return;
        }
        e.Handled = true;
    }

    internal void Reset()
    {
        Connection = FilmConnectionGuides.Default;
        InvalidateVisual();
    }

    private void MoveConnection(Point pointer)
    {
        Rect box = CanisterBounds;
        if (box.Width <= 0 || box.Height <= 0) return;
        double position = _activeGuide == GuideLine.Seam ? (pointer.X - _grabOffset - box.X) / box.Width
                                                        : (pointer.Y - _grabOffset - box.Y) / box.Height;
        MoveGuide(_activeGuide, position);
    }

    private void MoveGuide(GuideLine guide, double value)
    {
        Connection = guide switch
        {
            GuideLine.Seam => Connection with { X = Math.Clamp(value, 0, 1) },
            GuideLine.Top => Connection with { Top = Math.Clamp(value, 0, Connection.Bottom - FilmConnectionGuides.MinimumSpan) },
            _ => Connection with { Bottom = Math.Clamp(value, Connection.Top + FilmConnectionGuides.MinimumSpan, 1) },
        };
        InvalidateVisual();
    }
}

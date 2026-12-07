using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OpenRevelare.Gui.Controls;

public sealed class SegmentedTrack : Decorator
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<SegmentedTrack>();
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<SegmentedTrack>();
    public static readonly StyledProperty<IBrush?> IndicatorBrushProperty =
        AvaloniaProperty.Register<SegmentedTrack, IBrush?>(nameof(IndicatorBrush));
    private static readonly StyledProperty<double> IndicatorLeftProperty =
        AvaloniaProperty.Register<SegmentedTrack, double>("IndicatorLeft");
    private static readonly StyledProperty<double> IndicatorWidthProperty =
        AvaloniaProperty.Register<SegmentedTrack, double>("IndicatorWidth");

    private Control? _selection;
    private Rect _target;
    private bool _updateQueued;
    private readonly Transitions _slide =
    [
        Slide(IndicatorLeftProperty),
        Slide(IndicatorWidthProperty),
    ];

    static SegmentedTrack() => AffectsRender<SegmentedTrack>(BackgroundProperty, CornerRadiusProperty,
        IndicatorBrushProperty, IndicatorLeftProperty, IndicatorWidthProperty);

    public SegmentedTrack()
    {
        LayoutUpdated += (_, _) => UpdateIndicator();
        AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, _) => UpdateIndicator());
    }

    public IBrush? IndicatorBrush
    {
        get => GetValue(IndicatorBrushProperty);
        set => SetValue(IndicatorBrushProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WatchOptions(Child, true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WatchOptions(Child, false);
        Transitions = null;
        _selection = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChildProperty && this.IsAttachedToVisualTree())
        {
            WatchOptions(change.OldValue as Control, false);
            WatchOptions(Child, true);
        }
    }

    private void WatchOptions(Control? content, bool watch)
    {
        if (content is not Panel panel) return;
        foreach (Control option in panel.Children)
        {
            if (watch) option.Classes.CollectionChanged += OnOptionClassChanged;
            else option.Classes.CollectionChanged -= OnOptionClassChanged;
        }
    }

    private void OnOptionClassChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_updateQueued) return;
        _updateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _updateQueued = false;
            if (this.IsAttachedToVisualTree()) UpdateIndicator();
        }, DispatcherPriority.Render);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Child is not Panel panel || e.Source is not Button focused)
            return;

        var choices = panel.Children.OfType<Button>().Where(button => button.IsEffectivelyEnabled && button.IsVisible).ToArray();
        int index = Array.IndexOf(choices, focused);
        if (index < 0) return;
        int target = e.Key switch
        {
            Key.Left => Math.Max(0, index - 1),
            Key.Right => Math.Min(choices.Length - 1, index + 1),
            Key.Home => 0,
            Key.End => choices.Length - 1,
            _ => -1,
        };
        if (target < 0) return;

        e.Handled = true;
        Button choice = choices[target];
        choice.Focus(NavigationMethod.Directional);
        if (choice != focused) choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private void UpdateIndicator()
    {
        if (!IsEffectivelyVisible) return;
        Control? selected = Child switch
        {
            TabStrip strip => strip.ContainerFromIndex(strip.SelectedIndex),
            Panel panel => panel.Children.FirstOrDefault(option => option.Classes.Contains("active") || option.Classes.Contains("selected")),
            _ => null,
        };
        if (selected is null)
        {
            if (_selection is null) return;
            _selection = null;
            InvalidateVisual();
            return;
        }
        if (selected.Bounds.Width <= 0 || selected.TranslatePoint(default, this) is not { } pos) return;

        var next = new Rect(pos, selected.Bounds.Size);
        if (ReferenceEquals(selected, _selection) && next == _target) return;
        Transitions = _selection is not null && !ReferenceEquals(selected, _selection) && !ReduceMotion() ? _slide : null;
        _selection = selected;
        _target = next;
        SetValue(IndicatorLeftProperty, next.X);
        SetValue(IndicatorWidthProperty, next.Width);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double radius = CornerRadius.TopLeft;
        context.DrawRectangle(Background, null, new Rect(Bounds.Size), radius, radius);
        double width = GetValue(IndicatorWidthProperty);
        if (_selection is null || width <= 0) return;
        radius = Math.Max(0, radius - Padding.Left);
        context.DrawRectangle(IndicatorBrush, null,
            new Rect(GetValue(IndicatorLeftProperty), _target.Y, width, _target.Height), radius, radius);
    }

    private static DoubleTransition Slide(AvaloniaProperty property) => new()
    {
        Property = property,
        Duration = TimeSpan.FromMilliseconds(360),
        Easing = new SplineEasing { X1 = .34, Y1 = .96, X2 = .60, Y2 = .99 },
    };

    private static bool ReduceMotion()
    {
        if (OperatingSystem.IsMacOS())
        {
            nint workspace = SendObject(GetClass("NSWorkspace"), Selector("sharedWorkspace"));
            return workspace != 0 && SendBool(workspace, Selector("accessibilityDisplayShouldReduceMotion"));
        }
        if (OperatingSystem.IsWindows() && SystemParametersInfo(0x1042, 0, out bool enabled, 0))
            return !enabled;
        return false;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern nint GetClass(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendObject(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)] private static extern bool SendBool(nint receiver, nint selector);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SystemParametersInfo(uint action, uint parameter,
        [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
}

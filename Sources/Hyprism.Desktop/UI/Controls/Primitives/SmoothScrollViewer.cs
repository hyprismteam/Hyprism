// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Hyprism.Desktop.Controls;

/// <summary>
/// A scroll viewer with eased wheel scrolling and optional browser-style middle-click auto-scroll.
/// </summary>
public sealed class SmoothScrollViewer : ScrollViewer
{
    public static readonly StyledProperty<bool> IsPastTopProperty =
        AvaloniaProperty.Register<SmoothScrollViewer, bool>(
            nameof(IsPastTop),
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string?> ScrollContextKeyProperty =
        AvaloniaProperty.Register<SmoothScrollViewer, string?>(nameof(ScrollContextKey));

    public static readonly StyledProperty<bool> EnableMiddleClickAutoScrollProperty =
        AvaloniaProperty.Register<SmoothScrollViewer, bool>(
            nameof(EnableMiddleClickAutoScroll),
            defaultValue: false);

    public static readonly StyledProperty<bool> IsWheelEasingEnabledProperty =
        AvaloniaProperty.Register<SmoothScrollViewer, bool>(
            nameof(IsWheelEasingEnabled),
            defaultValue: true);

    private const double WheelStep = 92;
    private const double TickMilliseconds = 16.0;
    private const double AutoScrollDeadZone = 14;
    private const double AutoScrollAccelerationPerTick = 0.14;
    private const double AutoScrollMaximumVelocity = 1625;
    private const double AutoScrollBaseVelocity = 137.5;
    private const double AutoScrollStopVelocity = 1.25;
    private const double AutoScrollEasingExponent = 1.12;
    private const double AutoScrollEasingScale = 18;
    private readonly Cursor _autoScrollIdleCursor = new(StandardCursorType.SizeAll);
    private readonly Cursor _autoScrollUpCursor = new(StandardCursorType.TopSide);
    private readonly Cursor _autoScrollDownCursor = new(StandardCursorType.BottomSide);
    private readonly WheelScrollAxis _wheelX = new();
    private readonly WheelScrollAxis _wheelY = new();
    private bool _isAutoScrolling;
    private ScrollFrame? _pendingFrame;
    private long _lastFrameTimestamp;
    private Point _autoScrollAnchor;
    private double _autoScrollVelocity;
    private double _autoScrollTargetVelocity;
    private Cursor? _previousCursor;
    private IPointer? _capturedPointer;
    private bool _isApplyingOffset;

    public SmoothScrollViewer()
    {
        // Focus changes must never move the page implicitly. Scrolling remains
        // an explicit pointer or keyboard action.
        BringIntoViewOnFocusChange = false;
    }

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public bool IsPastTop
    {
        get => GetValue(IsPastTopProperty);
        set => SetValue(IsPastTopProperty, value);
    }

    public string? ScrollContextKey
    {
        get => GetValue(ScrollContextKeyProperty);
        set => SetValue(ScrollContextKeyProperty, value);
    }

    public bool EnableMiddleClickAutoScroll
    {
        get => GetValue(EnableMiddleClickAutoScrollProperty);
        set => SetValue(EnableMiddleClickAutoScrollProperty, value);
    }

    public bool IsWheelEasingEnabled
    {
        get => GetValue(IsWheelEasingEnabledProperty);
        set => SetValue(IsWheelEasingEnabledProperty, value);
    }

    public bool KeepEndInView { get; set; }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        => HandlePointerWheelChanged(e);

    internal void HandlePointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!IsWheelEasingEnabled)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        var maxX = Math.Max(0, Extent.Width - Viewport.Width);
        var maxY = Math.Max(0, Extent.Height - Viewport.Height);
        var timestamp = Stopwatch.GetTimestamp();
        var scrollX = _wheelX.ScrollBy(Offset.X, -e.Delta.X * WheelStep, maxX, timestamp);
        var scrollY = _wheelY.ScrollBy(Offset.Y, -e.Delta.Y * WheelStep, maxY, timestamp);
        if (!scrollX && !scrollY)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        StopAutoScroll();
        EnsureFrameLoop();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (EnableMiddleClickAutoScroll && point.Properties.IsMiddleButtonPressed)
        {
            if (_isAutoScrolling)
            {
                StopAutoScroll();
            }
            else if (Extent.Height > Viewport.Height)
            {
                StopWheelScroll();
                _isAutoScrolling = true;
                _autoScrollAnchor = point.Position;
                _autoScrollVelocity = 0;
                _autoScrollTargetVelocity = 0;
                _previousCursor = Cursor;
                Cursor = _autoScrollIdleCursor;
                _capturedPointer = e.Pointer;
                e.Pointer.Capture(this);
            }

            e.Handled = true;
            return;
        }

        if (_isAutoScrolling)
            StopAutoScroll();

        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_isAutoScrolling)
        {
            var delta = e.GetPosition(this).Y - _autoScrollAnchor.Y;
            var distance = Math.Max(0, Math.Abs(delta) - AutoScrollDeadZone);
            _autoScrollTargetVelocity = distance == 0
                ? 0
                : Math.CopySign(
                    Math.Min(
                        AutoScrollMaximumVelocity,
                        Math.Pow(distance / AutoScrollEasingScale, AutoScrollEasingExponent) * AutoScrollBaseVelocity),
                    delta);
            UpdateAutoScrollCursor();
            if (_autoScrollTargetVelocity != 0)
                EnsureFrameLoop();
            e.Handled = true;
            return;
        }

        base.OnPointerMoved(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_isAutoScrolling && e.Key == Key.Escape)
        {
            StopAutoScroll();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopAutoScroll();
        StopWheelScroll();
        _pendingFrame = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OffsetProperty)
        {
            if (!_isApplyingOffset && Presenter is SmoothScrollContentPresenter { IsArrangingContent: true })
            {
                // Layout moved the scroll anchor. The remaining wheel distance is still due.
                var shift = change.GetNewValue<Vector>() - change.GetOldValue<Vector>();
                _wheelX.ShiftTarget(shift.X);
                _wheelY.ShiftTarget(shift.Y);
            }
            else if (!_isApplyingOffset)
                StopWheelScroll();

            SetCurrentValue(IsPastTopProperty, Offset.Y > 6);
        }
        else if (change.Property == ScrollContextKeyProperty)
        {
            ResetScrollPosition();
        }
    }

    private void EnsureFrameLoop()
    {
        if (_pendingFrame is not null || !this.IsAttachedToVisualTree() || !IsEffectivelyVisible)
            return;

        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        RequestScrollFrame();
    }

    private void RequestScrollFrame()
    {
        _pendingFrame = new ScrollFrame(this);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_pendingFrame is { } frame)
            context.Custom(frame);
    }

    private void OnFrameRendered(ScrollFrame frame, long timestamp)
    {
        if (!ReferenceEquals(_pendingFrame, frame))
            return;

        _pendingFrame = null;
        if (!IsEffectivelyVisible || !this.IsAttachedToVisualTree())
        {
            StopWheelScroll();
            StopAutoScroll();
            return;
        }
        var deltaMilliseconds = Stopwatch.GetElapsedTime(_lastFrameTimestamp, timestamp).TotalMilliseconds;
        _lastFrameTimestamp = timestamp;

        var maxX = Math.Max(0, Extent.Width - Viewport.Width);
        var maxY = Math.Max(0, Extent.Height - Viewport.Height);
        if (_isAutoScrolling)
        {
            _autoScrollVelocity += (_autoScrollTargetVelocity - _autoScrollVelocity) *
                                   EasePerFrame(AutoScrollAccelerationPerTick, deltaMilliseconds);
            if (Math.Abs(_autoScrollVelocity) < AutoScrollStopVelocity && _autoScrollTargetVelocity == 0)
                _autoScrollVelocity = 0;

            var next = Math.Clamp(Offset.Y + _autoScrollVelocity * deltaMilliseconds / 1000.0, 0, maxY);
            SetAnimatedOffset(new Vector(Offset.X, next));
            if ((next <= 0 && _autoScrollVelocity < 0) ||
                (next >= maxY && _autoScrollVelocity > 0))
            {
                _autoScrollVelocity = 0;
                _autoScrollTargetVelocity = 0;
                Cursor = _autoScrollIdleCursor;
            }
        }

        if (_wheelX.IsMoving || _wheelY.IsMoving)
        {
            SetAnimatedOffset(new Vector(
                _wheelX.GetOffset(Offset.X, maxX, timestamp),
                _wheelY.GetOffset(Offset.Y, maxY, timestamp)));
        }

        if (_wheelX.IsMoving || _wheelY.IsMoving ||
            _isAutoScrolling && (_autoScrollVelocity != 0 || _autoScrollTargetVelocity != 0))
            RequestScrollFrame();
        else
            InvalidateVisual();
    }

    // The UI animation clock can tick many times before the window draws once.
    // Queue one offset update from the render thread for each painted scroll frame.
    private sealed class ScrollFrame(SmoothScrollViewer viewer) : ICustomDrawOperation
    {
        private int _posted;
        public Rect Bounds { get; } = new(viewer.Bounds.Size);
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            if (Interlocked.Exchange(ref _posted, 1) == 0)
            {
                var timestamp = Stopwatch.GetTimestamp();
                Dispatcher.UIThread.Post(() => viewer.OnFrameRendered(this, timestamp), DispatcherPriority.Render);
            }
        }
    }

    private static double EasePerFrame(double perTickFactor, double deltaMilliseconds)
        => 1 - Math.Pow(1 - perTickFactor, Math.Max(0, deltaMilliseconds) / TickMilliseconds);

    private void StopWheelScroll()
    {
        _wheelX.Stop();
        _wheelY.Stop();
    }

    private void SetAnimatedOffset(Vector offset)
    {
        _isApplyingOffset = true;
        try
        {
            Offset = offset;
        }
        finally
        {
            _isApplyingOffset = false;
        }
    }

    private void ResetScrollPosition()
    {
        StopWheelScroll();
        _pendingFrame = null;
        StopAutoScroll();
        Offset = new Vector(0, 0);
        SetCurrentValue(IsPastTopProperty, false);
    }

    private void StopAutoScroll()
    {
        if (!_isAutoScrolling)
            return;

        _isAutoScrolling = false;
        _autoScrollVelocity = 0;
        _autoScrollTargetVelocity = 0;
        Cursor = _previousCursor;
        _previousCursor = null;
        _capturedPointer?.Capture(null);
        _capturedPointer = null;
    }

    private void UpdateAutoScrollCursor()
    {
        if (_autoScrollTargetVelocity < 0)
        {
            Cursor = _autoScrollUpCursor;
        }
        else if (_autoScrollTargetVelocity > 0)
        {
            Cursor = _autoScrollDownCursor;
        }
        else
        {
            Cursor = _autoScrollIdleCursor;
        }
    }
}

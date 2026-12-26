// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;

namespace Hyprism.Desktop.Controls;

internal sealed class HorizontalPageSlide
{
    private static readonly ConditionalWeakTable<Control, HorizontalPageSlide> Slides = new();
    private static readonly CubicEaseInOut DefaultEasing = new();
    private readonly Control _page;
    private CompositionVisual? _movingVisual;
    private Task? _firstCommit;
    private double _startOffset;
    private double _targetOffset;
    private int _revision;

    private HorizontalPageSlide(Control page)
    {
        _page = page;
        page.DetachedFromVisualTree += (_, _) =>
        {
            if (IsMoving)
                SetOffset(_targetOffset);
        };
    }

    public static HorizontalPageSlide For(Control page) =>
        Slides.GetValue(page, static control => new HorizontalPageSlide(control));

    public bool IsMoving => _movingVisual is not null;

    public void SetOffset(double offset)
    {
        ++_revision;
        if (_movingVisual is { } visual)
        {
            if (!visual.IsDisposed)
                visual.Translation = default;
            _movingVisual = null;
            _firstCommit = null;
        }
        SetLayoutOffset(offset);
    }

    public Task MoveToAsync(double offset)
    {
        var transition = (_page.RenderTransform as TranslateTransform)?.Transitions?
            .OfType<DoubleTransition>().FirstOrDefault(t => t.Property == TranslateTransform.XProperty);
        return MoveToAsync(offset, transition?.Duration ?? TimeSpan.Zero, transition?.Easing);
    }

    public async Task MoveToAsync(double offset, TimeSpan duration, Easing? easing = null)
    {
        var start = ((TranslateTransform)_page.RenderTransform!).X;
        var visual = ElementComposition.GetElementVisual(_page);
        if (visual is null || duration <= TimeSpan.Zero || (!IsMoving && start == offset))
        {
            SetOffset(offset);
            return;
        }

        var revision = ++_revision;
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = duration;
        var starting = !ReferenceEquals(_movingVisual, visual);
        if (starting)
        {
            _startOffset = start;
            // Keep the offscreen endpoint as the base value. Resetting Translation to zero
            // then clears even a pending animation when navigation or a resize interrupts it.
            visual.Translation = new Vector3D(start != 0 ? start : offset, 0, 0);
        }
        if (starting || _firstCommit is { IsCompleted: false })
            animation.InsertKeyFrame(0, new Vector3((float)_startOffset, 0, 0));
        // A reversal without a first keyframe starts at the current compositor position.
        animation.InsertKeyFrame(1, new Vector3((float)offset, 0, 0), easing ?? DefaultEasing);
        visual.StartAnimation(nameof(visual.Translation), animation);
        _movingVisual = visual;
        _targetOffset = offset;
        // Keep the entire page inside its layout viewport while the compositor moves it.
        SetLayoutOffset(0);

        var commit = visual.Compositor.RequestCommitAsync();
        if (starting)
            _firstCommit = commit;
        await commit;
        await Task.Delay(duration);
        if (revision == _revision)
            SetOffset(offset);
    }

    private void SetLayoutOffset(double offset)
    {
        var translation = (TranslateTransform)_page.RenderTransform!;
        if (translation.X == offset && !translation.IsAnimating(TranslateTransform.XProperty))
            return;

        var transitions = translation.Transitions;
        translation.Transitions = null;
        translation.X = offset;
        translation.Transitions = transitions;
    }
}

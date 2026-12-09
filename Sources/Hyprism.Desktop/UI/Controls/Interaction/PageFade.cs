// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace Hyprism.Desktop.Controls;

public sealed class PageFade : AvaloniaObject
{
    private const string Opacity = nameof(CompositionVisual.Opacity);

    public static readonly AttachedProperty<DoubleTransition?> TransitionProperty =
        AvaloniaProperty.RegisterAttached<PageFade, Control, DoubleTransition?>("Transition");

    static PageFade()
    {
        TransitionProperty.Changed.AddClassHandler<Control>((page, change) =>
        {
            page.AttachedToVisualTree -= OnAttached;
            if (change.NewValue is DoubleTransition)
                page.AttachedToVisualTree += OnAttached;
            Configure(page);
        });
    }

    public static DoubleTransition? GetTransition(Control page) => page.GetValue(TransitionProperty);
    public static void SetTransition(Control page, DoubleTransition? value) => page.SetValue(TransitionProperty, value);

    public static void SetImmediately(Control page, double opacity)
    {
        page.SetCurrentValue(Visual.OpacityProperty, opacity);
        if (GetTransition(page) is null || ElementComposition.GetElementVisual(page) is not { } visual)
            return;

        var animations = visual.ImplicitAnimations;
        visual.ImplicitAnimations = null;
        // A changed base value cancels both queued and running animations in the same commit.
        if (visual.Opacity == (float)opacity && animations?.ContainsKey(Opacity) == true)
            visual.Opacity = opacity == 0 ? 1 : 0;
        visual.Opacity = (float)opacity;
        visual.ImplicitAnimations = animations;
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        var page = (Control)sender!;
        if (ElementComposition.GetElementVisual(page) is { } visual)
            visual.Opacity = (float)page.Opacity;
        Configure(page);
    }

    private static void Configure(Control page)
    {
        if (ElementComposition.GetElementVisual(page) is not { } visual)
            return;
        if (GetTransition(page) is not { Duration.Ticks: > 0 } transition)
        {
            visual.ImplicitAnimations?.Remove(Opacity);
            return;
        }

        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.Target = Opacity;
        animation.Duration = transition.Duration;
        animation.InsertExpressionKeyFrame(1, "this.FinalValue", transition.Easing);
        (visual.ImplicitAnimations ??= visual.Compositor.CreateImplicitAnimationCollection())[Opacity] = animation;
    }
}

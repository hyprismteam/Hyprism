// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Hyprism.Desktop.Controls;

/// <summary>
/// Routes wheel input from the content presenter to its owning smooth scroll viewer.
/// </summary>
public sealed class SmoothScrollContentPresenter : ScrollContentPresenter
{
    internal bool IsArrangingContent { get; private set; }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var oldHeight = Extent.Height;
        var atEnd = TemplatedParent is SmoothScrollViewer { KeepEndInView: true } &&
                    oldHeight > Viewport.Height && Offset.Y >= oldHeight - Viewport.Height;
        IsArrangingContent = true;
        try
        {
            var result = base.ArrangeOverride(finalSize);
            if (atEnd && Extent.Height != oldHeight)
                SetCurrentValue(OffsetProperty, Offset.WithY(Math.Max(0, Extent.Height - Viewport.Height)));
            return result;
        }
        finally
        {
            IsArrangingContent = false;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (this.FindAncestorOfType<ScrollViewer>() is SmoothScrollViewer viewer)
        {
            viewer.HandlePointerWheelChanged(e);
            return;
        }

        base.OnPointerWheelChanged(e);
    }
}

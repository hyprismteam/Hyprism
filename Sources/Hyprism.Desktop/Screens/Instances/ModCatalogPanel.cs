// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Hyprism.Desktop.Controls;

namespace Hyprism.Desktop.Screens.Instances;

/// <summary>Virtualizes the catalog's uniform rows, keeping their templates attached for reuse.</summary>
public sealed class ModCatalogPanel : RecyclingRowsPanel
{
    private ScrollViewer? _scroll;
    private Rect _viewport;
    private double _rowHeight = 1;

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        _rowHeight = 1;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroll = this.FindAncestorOfType<ScrollViewer>();
        if (_scroll is not null)
        {
            _scroll.PropertyChanged += OnScrollPropertyChanged;
            UpdateViewport();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scroll is not null)
            _scroll.PropertyChanged -= OnScrollPropertyChanged;
        _scroll = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScrollPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.OffsetProperty || e.Property == ScrollViewer.ViewportProperty)
            UpdateViewport();
    }

    private void UpdateViewport()
    {
        // The list owns this scroll viewer. Its visible rows stay the same as the page slides.
        var previous = VisibleRange();
        _viewport = new Rect(new Point(0, _scroll!.Offset.Y), _scroll.Viewport);
        if (previous != VisibleRange())
            InvalidateMeasure();
    }

    private (int First, int Last) VisibleRange()
    {
        var count = Items.Count;
        var top = Math.Clamp(_viewport.Y / _rowHeight, 0, count);
        var bottom = Math.Clamp(_viewport.Bottom / _rowHeight, top, count);
        return (Math.Min((int)top, count - 1), Math.Min((int)Math.Ceiling(bottom), count));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Items.Count == 0)
            return default;

        var constraint = new Size(availableSize.Width, double.PositiveInfinity);
        // Text, badges and icons each occupy a single line or a fixed size in every row.
        // Measure a real row to follow font and DPI changes.
        var anchor = Realize(VisibleRange().First);
        anchor.Measure(constraint);
        _rowHeight = Math.Max(1, anchor.DesiredSize.Height);
        var (start, end) = VisibleRange();

        RecycleOutsideRange(start, end);

        for (var index = start; index < end; index++)
            Realize(index).Measure(constraint);
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : anchor.DesiredSize.Width,
            Items.Count * _rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, row) in Rows)
            row.Arrange(GetRowBounds(index, finalSize.Width));
        return finalSize;
    }

    protected override Rect GetRowBounds(int index, double width) =>
        new(0, index * _rowHeight, width, _rowHeight);
}

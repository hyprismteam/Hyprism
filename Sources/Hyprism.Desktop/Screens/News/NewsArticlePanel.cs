// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Hyprism.Desktop.Controls;

namespace Hyprism.Desktop.Screens.News;

/// <summary>Keeps a position for each article block, including blocks outside the viewport.</summary>
public sealed class NewsArticlePanel : RecyclingRowsPanel
{
    // The final entry is the bottom of the document. Measuring a block only corrects its own height.
    private double[] _starts = [];
    private double _width;
    private Rect _viewport;
    private IScrollAnchorProvider? _anchors;

    public NewsArticlePanel()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            var previous = VisibleRange();
            _viewport = e.EffectiveViewport;
            if (previous != VisibleRange())
                InvalidateMeasure();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        foreach (var row in Rows.Values)
            _anchors?.UnregisterAnchorCandidate(row);
        _anchors = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        _starts = [];
        base.OnItemsChanged(items, e);
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        foreach (var row in Rows.Values)
            _anchors?.UnregisterAnchorCandidate(row);
        _starts = [];
        base.OnItemsControlChanged(oldValue);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Items.Count == 0)
            return default;

        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : Bounds.Width;
        if (_starts.Length != Items.Count + 1 || width != _width)
        {
            _width = width;
            _starts = new double[Items.Count + 1];
            for (var i = 0; i < Items.Count; ++i)
                _starts[i + 1] = _starts[i] + EstimateHeight((NewsArticleBlockViewModel)Items[i]!, width);
        }

        var (first, end) = VisibleRange();
        RecycleOutsideRange(first, end);
        var constraint = new Size(width, double.PositiveInfinity);
        var top = _starts[first];
        var oldEnd = top;
        var index = first;
        // The last estimated row may be too early or too late. Fill the actual viewport in this pass.
        do
        {
            var row = Realize(index);
            row.Measure(constraint);
            top += Math.Max(1, row.DesiredSize.Height);
            oldEnd = _starts[++index];
            _starts[index] = top;
        } while (index < Items.Count && top <= _viewport.Bottom);

        if (index < end)
            RecycleOutsideRange(first, index);
        var correction = top - oldEnd;
        if (correction != 0)
            for (var i = index + 1; i < _starts.Length; ++i)
                _starts[i] += correction;
        return new Size(width, _starts[^1]);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, row) in Rows)
        {
            row.Arrange(GetRowBounds(index, finalSize.Width));
            _anchors?.RegisterAnchorCandidate(row);
        }
        return finalSize;
    }

    protected override void Recycle(int index, Control row)
    {
        _anchors?.UnregisterAnchorCandidate(row);
        base.Recycle(index, row);
    }

    protected override Rect GetRowBounds(int index, double width) =>
        new(0, _starts[index], width, _starts[index + 1] - _starts[index]);

    private (int First, int End) VisibleRange()
    {
        if (_starts.Length < 2)
            return (0, 0);
        return (IndexAt(_viewport.Y), IndexAt(_viewport.Bottom) + 1);
    }

    private int IndexAt(double y)
    {
        var index = Array.BinarySearch(_starts, y);
        return Math.Clamp(index >= 0 ? index : ~index - 1, 0, _starts.Length - 2);
    }

    private static double EstimateHeight(NewsArticleBlockViewModel block, double width)
    {
        var height = block.Kind switch
        {
            "image" => Math.Clamp(width / block.ImageAspectRatio, 120, 520),
            "youtube" => width / AspectRatioPanel.DefaultRatio,
            "divider" => 17, // Includes the vertical inset around the rule.
            _ => EstimateTextHeight(block, width)
        };
        return Math.Ceiling(height) + block.SpacingAfter;
    }

    private static double EstimateTextHeight(NewsArticleBlockViewModel block, double width)
    {
        int length = 0, breaks = 0;
        foreach (var node in block.Nodes)
            CountText(node, ref length, ref breaks);
        var fontSize = block.IsHeading ? block.HeadingSize : 16;
        var lineHeight = block.IsHeading ? fontSize * 1.25 : 28;
        var textWidth = Math.Max(fontSize, width - (block.ListDepth + (block.ListMarker is null ? 0 : 1)) * 28);
        var lines = Math.Max(1 + breaks, Math.Ceiling(length * fontSize * 0.5 / textWidth));
        return lines * lineHeight + (block.IsQuote ? 32 : 0);
    }

    private static void CountText(NewsContentNode node, ref int length, ref int breaks)
    {
        if (node.Text is { } text)
        {
            length += text.Length;
            breaks += text.AsSpan().Count('\n');
        }
        if (node.Kind == "line-break")
            ++breaks;
        foreach (var child in node.Children)
            CountText(child, ref length, ref breaks);
    }
}

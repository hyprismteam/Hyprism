// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Hyprism.Desktop.Controls;

/// <summary>Keeps virtual rows attached for reuse with the same container template.</summary>
public abstract class RecyclingRowsPanel : VirtualizingPanel
{
    private readonly Dictionary<object, Stack<Control>> _pools = [];
    private readonly Dictionary<Control, object> _keys = [];
    protected Dictionary<int, Control> Rows { get; } = [];

    protected abstract Rect GetRowBounds(int index, double width);

    protected Control Realize(int index)
    {
        if (Rows.TryGetValue(index, out var row))
            return row;

        var generator = ItemContainerGenerator!;
        var item = Items[index];
        if (!generator.NeedsContainer(item, index, out var key))
            row = (Control)item!;
        else if (key is null || !_pools.TryGetValue(key, out var pool) || !pool.TryPop(out row))
        {
            row = generator.CreateContainer(item, index, key);
            if (key is not null)
                _keys.Add(row, key);
        }

        generator.PrepareItemContainer(row, item, index);
        Rows.Add(index, row);
        if (row.Parent is null)
            AddInternalChild(row);
        else
            row.IsVisible = true;
        generator.ItemContainerPrepared(row, item, index);
        return row;
    }

    protected void RecycleOutsideRange(int first, int end)
    {
        foreach (var (index, row) in Rows)
            if ((index < first || index >= end) && !row.IsKeyboardFocusWithin)
                Recycle(index, row);
    }

    protected virtual void Recycle(int index, Control row)
    {
        Rows.Remove(index);
        ItemContainerGenerator!.ClearItemContainer(row);
        if (_keys.TryGetValue(row, out var key))
        {
            row.IsVisible = false;
            row.DataContext = null;
            if (!_pools.TryGetValue(key, out var pool))
                _pools.Add(key, pool = new Stack<Control>());
            pool.Push(row);
        }
        else
            RemoveInternalChild(row);
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        Rows.Clear();
        _keys.Clear();
        _pools.Clear();
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        foreach (var (index, row) in Rows)
            if (index >= items.Count || !(ReferenceEquals(row.DataContext, items[index]) || ReferenceEquals(row, items[index])))
                Recycle(index, row);
        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || !IsEffectivelyVisible)
            return null;
        UpdateLayout();
        // Wrapping newly realized neighbors can move the requested row in the first layout pass.
        Rect bounds;
        do
        {
            bounds = GetRowBounds(index, Bounds.Width);
            this.BringIntoView(bounds);
            UpdateLayout();
        } while (index < Items.Count && bounds != GetRowBounds(index, Bounds.Width));
        return ContainerFromIndex(index);
    }

    protected override Control? ContainerFromIndex(int index) => Rows.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, row) in Rows)
            if (ReferenceEquals(row, container))
                return index;
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() =>
        Rows.OrderBy(pair => pair.Key).Select(pair => pair.Value);

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        if (Items.Count == 0)
            return null;
        var index = from is Control row ? IndexFromContainer(row) : -1;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Items.Count - 1,
            NavigationDirection.Down or NavigationDirection.Next when index >= 0 => index + 1,
            NavigationDirection.Up or NavigationDirection.Previous when index >= 0 => index - 1,
            _ => index
        };
        return target == index ? from : ScrollIntoView(wrap ? (target + Items.Count) % Items.Count : target);
    }
}

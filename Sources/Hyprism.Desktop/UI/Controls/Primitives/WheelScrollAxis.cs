// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;

namespace Hyprism.Desktop.Controls;

internal sealed class WheelScrollAxis
{
    private static readonly long DurationTicks =
        (long)(MotionDurations.WheelScrollStep.TotalSeconds * Stopwatch.Frequency);
    private readonly Queue<(long Start, double Distance)> _steps = new();
    private double _target;

    public bool IsMoving => _steps.Count != 0;

    public bool ScrollBy(double offset, double distance, double maximum, long timestamp)
    {
        if (distance == 0)
            return false;

        if (!IsMoving || (_target - offset) * distance < 0)
        {
            Stop();
            _target = offset;
        }

        var target = Math.Clamp(_target + distance, 0, maximum);
        var travel = target - _target;
        if (travel * distance > 0)
        {
            _steps.Enqueue((timestamp, travel));
            _target = target;
        }

        return distance > 0 ? offset < maximum : offset > 0;
    }

    public double GetOffset(double offset, double maximum, long timestamp)
    {
        if (!IsMoving)
            return offset;

        // A wheel event can reach the UI before the callback for an earlier rendered frame.
        // Retire steps only when that frame's timestamp has passed their end.
        while (_steps.TryPeek(out var oldest) && timestamp - oldest.Start >= DurationTicks)
            _steps.Dequeue();

        var position = _target;
        foreach (var step in _steps)
        {
            // Each wheel step starts and ends at zero velocity. A new step adds its
            // own motion without changing the speed of the steps already in flight.
            var t = Math.Max(0, (double)(timestamp - step.Start) / DurationTicks);
            var remaining = (1 - t) * (1 - t) * (1 + 2 * t);
            position -= step.Distance * remaining;
        }

        if ((position >= maximum && _target > maximum) || (position <= 0 && _target < 0))
            Stop();
        return Math.Clamp(position, 0, maximum);
    }

    public void Stop() => _steps.Clear();

    public void ShiftTarget(double distance) => _target += distance;
}

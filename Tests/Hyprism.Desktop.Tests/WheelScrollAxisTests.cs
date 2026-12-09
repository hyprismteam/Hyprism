// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using Hyprism.Desktop.Controls;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class WheelScrollAxisTests
{
    [Theory]
    [InlineData(92)]
    [InlineData(-92)]
    public void RepeatedInputPreservesPositionAndSpeedWhileAddingTheFullDistance(double step)
    {
        const double start = 500;
        const double maximum = 1000;
        var single = new WheelScrollAxis();
        var burst = new WheelScrollAxis();
        single.ScrollBy(start, step, maximum, 0);
        burst.ScrollBy(start, step, maximum, 0);

        var lastFrame = Milliseconds(63);
        var displayed = burst.GetOffset(start, maximum, lastFrame);
        var input = Milliseconds(77);
        Assert.True(burst.ScrollBy(displayed, step, maximum, input));
        Assert.Equal(displayed, burst.GetOffset(displayed, maximum, lastFrame), 8);
        Assert.Equal(single.GetOffset(start, maximum, input), burst.GetOffset(displayed, maximum, input), 8);

        // The extra tick contributes less than 0.02 pixels in its first millisecond.
        // Both animations keep the speed they had immediately before the input.
        var next = input + Milliseconds(1);
        Assert.InRange(Math.Abs(burst.GetOffset(displayed, maximum, next) -
                                single.GetOffset(displayed, maximum, next)), 0, 0.02);

        var previous = displayed;
        foreach (var time in new[] { 81, 93, 109, 145, 178, 221, 280 })
        {
            var position = burst.GetOffset(previous, maximum, Milliseconds(time));
            Assert.InRange((position - start) / step, (previous - start) / step, 2);
            previous = position;
        }

        Assert.Equal(start + 2 * step, previous);
        Assert.False(burst.IsMoving);
    }

    [Fact]
    public void InputAfterAnUnpaintedStepEndsKeepsThePendingFrameAtItsOriginalPosition()
    {
        var axis = new WheelScrollAxis();
        var single = new WheelScrollAxis();
        axis.ScrollBy(0, 92, 1000, 0);
        single.ScrollBy(0, 92, 1000, 0);
        var displayed = axis.GetOffset(0, 1000, Milliseconds(140));
        var frame = Milliseconds(155);
        axis.ScrollBy(displayed, 92, 1000, Milliseconds(190));

        Assert.Equal(single.GetOffset(displayed, 1000, frame), axis.GetOffset(displayed, 1000, frame), 8);
        Assert.Equal(184, axis.GetOffset(displayed, 1000, Milliseconds(400)));
    }

    [Fact]
    public void ReversingAtTheEdgeUsesTheDisplayedOffset()
    {
        var axis = new WheelScrollAxis();
        Assert.True(axis.ScrollBy(80, 92, 100, 0));
        var displayed = axis.GetOffset(80, 100, Milliseconds(55));
        Assert.InRange(displayed, 81, 99);
        Assert.True(axis.ScrollBy(displayed, 92, 100, Milliseconds(60)));
        Assert.True(axis.ScrollBy(displayed, -12.5, 100, Milliseconds(68)));
        Assert.Equal(displayed, axis.GetOffset(displayed, 100, Milliseconds(68)), 8);
        Assert.InRange(axis.GetOffset(displayed, 100, Milliseconds(90)), displayed - 12.5, displayed - 0.01);
        Assert.Equal(displayed - 12.5, axis.GetOffset(displayed, 100, Milliseconds(300)), 8);
        Assert.False(axis.ScrollBy(100, 92, 100, Milliseconds(310)));
    }

    private static long Milliseconds(int value) => (long)value * Stopwatch.Frequency / 1000;
}

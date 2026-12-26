// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Labs.Lottie;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Hyprism.Desktop.Controls;
using Hyprism.Desktop.Shell;
using SkiaSharp;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class LottieOpacityTests
{
    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void WizardAndStartupFramesFollowAncestorOpacity(bool startup, bool light)
    {
        var (icon, player) = CreateIcon(startup);
        player.AutoPlay = false;
        var content = new Border { Child = icon };
        var page = new Border { Child = content };
        var window = new Window
        {
            Width = 100,
            Height = 100,
            WindowDecorations = WindowDecorations.None,
            Background = light ? Brushes.White : Brushes.Black,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
            Content = page
        };

        try
        {
            window.Show();
            window.CaptureRenderedFrame()!.Dispose();

            int[] Capture(double pageOpacity, double contentOpacity, float progress)
            {
                page.Opacity = pageOpacity;
                content.Opacity = contentOpacity;
                player.Start();
                player.SeekToProgress(progress);
                player.Pause();
                using var frame = window.CaptureRenderedFrame()!;
                using var stream = new MemoryStream();
                frame.Save(stream, PngBitmapEncoderOptions.Default);
                stream.Position = 0;
                using var bitmap = SKBitmap.Decode(stream);
                return bitmap.Pixels.Select(p => light ? 255 - p.Green : (int)p.Green).ToArray();
            }

            var full = Capture(1, 1, 0.6f);
            Assert.True(full.Count(ink => ink > 100) > 100);
            var total = (double)full.Sum();
            Assert.InRange(Capture(0.5, 1, 0.6f).Sum() / total, 0.48, 0.52);
            Assert.InRange(Capture(0.5, 0.5, 0.6f).Sum() / total, 0.23, 0.27);
            Assert.Equal(0, Capture(0, 1, 0.6f).Sum());

            var next = Capture(1, 1, 0.1f);
            Assert.True(full.Zip(next).Count(p => Math.Abs(p.First - p.Second) > 32) > 100);
        }
        finally
        {
            window.Close();
        }
    }

    private static (Control Icon, Lottie Player) CreateIcon(bool startup)
    {
        if (startup)
        {
            var shell = new MainWindow();
            var player = shell.FindControl<Lottie>("StartupAnimation")!;
            var mark = shell.FindControl<Grid>("StartupMark")!;
            shell.FindControl<Grid>("StartupLoadingContent")!.Children.Remove(mark);
            shell.Close();
            return (mark, player);
        }

        var wizard = new WizardRevealIcon
        {
            AnimationPath = "/Assets/Lotties/avatar-reveal.json",
            PlaybackRate = 1
        };
        return (wizard, wizard.Animation);
    }
}

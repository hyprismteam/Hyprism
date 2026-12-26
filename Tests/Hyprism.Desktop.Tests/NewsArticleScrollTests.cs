// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Hyprism.Desktop.Controls;
using Hyprism.Desktop.Localization;
using Hyprism.Desktop.Platform;
using Hyprism.Desktop.Screens.News;
using Moq;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class NewsArticleScrollTests
{
    [AvaloniaTheory]
    [InlineData(960)]
    [InlineData(1360)]
    public async Task ThumbMovesForwardThroughBlocksOfDifferentHeights(int width)
    {
        var content = Enumerable.Range(0, 160).Select(i => (i % 36) switch
        {
            >= 24 and < 30 => new NewsContentNode { Kind = "youtube" },
            >= 30 => new NewsContentNode { Kind = "divider" },
            _ => Paragraph($"Change {i}")
        }).ToList();
        using var http = new HttpClient(new MockImageHandler());
        using var reader = await OpenAsync(content, http, width);
        var scroll = reader.Scroll;
        var thumb = scroll.GetVisualDescendants().OfType<ScrollBar>()
            .Single(bar => bar.Orientation == Orientation.Vertical)
            .GetVisualDescendants().OfType<Track>().Single().Thumb!;
        var previousY = thumb.Bounds.Y;
        var previousHeight = scroll.Extent.Height;
        for (var y = 0; y < previousHeight - scroll.Viewport.Height; y += 84)
        {
            scroll.Offset = new Vector(0, y);
            reader.Window.UpdateLayout();
            Assert.True(thumb.Bounds.Y >= previousY - 1, $"Thumb moved from {previousY} to {thumb.Bounds.Y} at {y}.");
            Assert.InRange(Math.Abs(scroll.Extent.Height - previousHeight), 0, 2);
            previousY = thumb.Bounds.Y;
            previousHeight = scroll.Extent.Height;
        }
        reader.Items.ScrollIntoView(content.Count - 1);
        Assert.NotNull(reader.Items.ContainerFromIndex(content.Count - 1));
        Assert.InRange(reader.Items.GetRealizedContainers().Count(), 1, 32);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(2.4)]
    [InlineData(0.5)]
    public async Task DelayedImagePreservesTheFollowingParagraphAndThumb(double? declaredRatio)
    {
        using var handler = new MockImageHandler();
        using var http = new HttpClient(handler);
        var content = Enumerable.Range(0, 45).Select(i => Paragraph($"Paragraph {i}")).ToList();
        content.Insert(0, new NewsContentNode
        {
            Kind = "image", ImageUrl = "https://cdn.example.com/delayed.png", AltText = "Preview",
            ImageAspectRatio = declaredRatio
        });
        using var reader = await OpenAsync(content, http, 1100);
        await AvaloniaTestWait.UntilAsync(() => handler.Requested);
        var scroll = reader.Scroll;
        var image = reader.Items.ContainerFromIndex(0)!;
        scroll.Offset = new Vector(0, image.TranslatePoint(default, scroll)!.Value.Y + 40);
        reader.Window.UpdateLayout();
        var paragraph = reader.Items.ContainerFromIndex(1)!;
        var top = paragraph.TranslatePoint(default, scroll)!.Value.Y;
        Assert.InRange(top, 0, scroll.Viewport.Height);
        var imageHeight = image.Bounds.Height;
        Assert.Equal(Math.Clamp(image.Bounds.Width / (declaredRatio ?? 16d / 9), 120, 520), imageHeight, 1.0);
        var extent = scroll.Extent.Height;
        var offset = scroll.Offset;

        handler.Release.SetResult();
        await AvaloniaTestWait.UntilAsync(() => reader.Model.SelectedNewsArticle!.Blocks[0].HasImage);
        reader.Window.UpdateLayout();

        Assert.Equal(top, paragraph.TranslatePoint(default, scroll)!.Value.Y, 0.5);
        Assert.Equal(imageHeight, image.Bounds.Height, 0.5);
        Assert.Equal(extent, scroll.Extent.Height, 0.5);
        Assert.Equal(offset, scroll.Offset);
    }

    [AvaloniaFact]
    public async Task JumpToAnUnmeasuredBlockUsesItsPositionAfterWrapping()
    {
        var content = Enumerable.Range(0, 130)
            .Select(i => Paragraph(string.Concat(Enumerable.Repeat($"Change {i} WWWW. ", 35))))
            .ToList();
        using var http = new HttpClient(new MockImageHandler());
        using var reader = await OpenAsync(content, http, 1100);
        reader.Scroll.ScrollToEnd();
        reader.Window.UpdateLayout();
        Assert.Equal(reader.Scroll.ScrollBarMaximum.Y, reader.Scroll.Offset.Y, 1.0);
        foreach (var index in new[] { 70, 5, 129, 70 })
        {
            reader.Items.ScrollIntoView(index);
            reader.Window.UpdateLayout();
            var row = Assert.IsAssignableFrom<Control>(reader.Items.ContainerFromIndex(index));
            var y = row.TranslatePoint(default, reader.Scroll)!.Value.Y;
            Assert.InRange(y, -1, reader.Scroll.Viewport.Height - row.Bounds.Height + 1);
        }
    }

    [AvaloniaFact]
    public async Task ReflowAboveTheReaderPreservesPendingWheelDistance()
    {
        var space = new Border { Height = 400 };
        var paragraph = new TextBlock { Text = "Reading position", Height = 60 };
        var scroll = new SmoothScrollViewer
        {
            Content = new StackPanel { Children = { space, paragraph, new Border { Height = 1000 } } }
        };
        var window = new Window { Width = 420, Height = 320, Content = scroll };
        try
        {
            window.Show();
            scroll.Offset = new Vector(0, 330);
            window.UpdateLayout();
            scroll.RegisterAnchorCandidate(paragraph);
            var before = paragraph.TranslatePoint(default, scroll)!.Value.Y;
            window.MouseWheel(new Point(120, 120), new Vector(0, -1), RawInputModifiers.None);
            space.Height += 80;
            window.UpdateLayout();
            Assert.InRange(paragraph.TranslatePoint(default, scroll)!.Value.Y, before - 92.5, before + 0.5);
            await AvaloniaTestWait.UntilAsync(
                () => Math.Abs(paragraph.TranslatePoint(default, scroll)!.Value.Y - (before - 92)) < 0.5,
                "remaining wheel distance after the anchor moved");
        }
        finally
        {
            window.Close();
        }
    }

    private static NewsContentNode Paragraph(string text) => new()
    {
        Kind = "paragraph", Children = [new NewsContentNode { Kind = "text", Text = text }]
    };

    private static async Task<Reader> OpenAsync(List<NewsContentNode> content, HttpClient http, int width)
    {
        const string url = "https://hytale.com/news/scroll-test";
        var news = new Mock<IHytaleNewsClient>();
        news.Setup(client => client.GetNewsAsync(It.IsAny<int>())).ReturnsAsync([new NewsItemResponse { Title = "Scroll test", Url = url }]);
        news.Setup(client => client.GetNewsArticleAsync(url)).ReturnsAsync(new NewsArticleResponse { Url = url, Content = content });
        var model = new NewsViewModel(news.Object, Mock.Of<IExternalUriLauncher>(), http, new StringLocalizer("en-US"));
        var view = new NewsView { DataContext = model };
        var window = new Window { Width = width, Height = 750, Content = view };
        window.Show();
        await model.LoadAsync();
        await model.FeaturedNews!.OpenCommand.ExecuteAsync(null);
        window.UpdateLayout();
        var scroll = view.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(control => control.Classes.Contains("newsArticleScroll") && control.IsEffectivelyVisible);
        return new Reader(window, model, scroll, scroll.GetVisualDescendants().OfType<NewsArticleItemsControl>().First());
    }

    private sealed record Reader(Window Window, NewsViewModel Model, ScrollViewer Scroll, NewsArticleItemsControl Items) : IDisposable
    {
        public void Dispose()
        {
            Window.Close();
            Model.Dispose();
        }
    }

    private sealed class MockImageHandler : HttpMessageHandler
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Requested => _requested;
        private volatile bool _requested;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requested = true;
            await Release.Task.WaitAsync(cancellationToken);
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
        }
    }
}

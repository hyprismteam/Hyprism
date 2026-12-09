// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Hyprism.Core.Game.Mods;
using Hyprism.Core.Models;
using Hyprism.Desktop.Controls;
using Hyprism.Desktop.Localization;
using Hyprism.Desktop.Platform;
using Hyprism.Desktop.Screens.Instances;
using Hyprism.Desktop.Screens.News;
using Hyprism.Desktop.Shell;
using Moq;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class AvaloniaPerformanceTests
{
    [AvaloniaFact]
    public async Task PageFadeCanReverseAndSnapWithoutTickingOpacityOnTheDispatcher()
    {
        var page = new Border();
        PageFade.SetTransition(page, new DoubleTransition { Duration = TimeSpan.FromSeconds(1.8) });
        var window = new Window { Content = page };
        try
        {
            window.Show();
            var visual = ElementComposition.GetElementVisual(page)!;
            Assert.True(visual.ImplicitAnimations!.ContainsKey(nameof(visual.Opacity)));
            var changes = 0;
            page.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.OpacityProperty)
                    changes++;
            };
            page.Opacity = 0;
            await visual.Compositor.RequestCommitAsync();
            page.Opacity = 1;
            PageFade.SetImmediately(page, 1);
            await visual.Compositor.RequestCommitAsync();
            Assert.Equal(2, changes);
            Assert.Equal(1, visual.Opacity);
            PageFade.SetTransition(page, new DoubleTransition { Duration = TimeSpan.Zero });
            page.Opacity = 0;
            await visual.Compositor.RequestCommitAsync();
            Assert.False(visual.ImplicitAnimations.ContainsKey(nameof(visual.Opacity)));
            Assert.Equal(0, visual.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MainWindowInitialVisualTreeStaysWithinBudget()
    {
        var window = new MainWindow();

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var visualCount = window.GetVisualDescendants().Count();
            var deferredPages = window.GetVisualDescendants()
                .OfType<DeferredContentControl>()
                .ToList();

            Assert.InRange(visualCount, 1, 160);
            Assert.Equal(4, deferredPages.Count);
            Assert.All(deferredPages, page => Assert.Null(page.Content));
            Assert.DoesNotContain(window.GetVisualDescendants(), visual => visual is InstancesView);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DeferredContentIsRealizedOnceAndRetained()
    {
        var child = new Border();
        var deferred = new DeferredContentControl
        {
            DeferredContent = child
        };
        var window = new Window { Content = deferred };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.False(deferred.IsVisible);
            Assert.Null(deferred.Content);

            deferred.IsActive = true;
            Assert.True(deferred.IsVisible);
            Assert.Same(child, deferred.Content);

            deferred.IsActive = false;
            Assert.False(deferred.IsVisible);
            Assert.Same(child, deferred.Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void InstanceFeatureListsUseVirtualizingPanels()
    {
        var mods = new InstanceModsView();
        var worlds = new InstanceWorldsView();
        var host = new Grid
        {
            Children = { mods, worlds }
        };
        var window = new Window { Content = host };

        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var lists = host.GetVisualDescendants()
                .OfType<ListBox>()
                .Where(list => list.Classes.Contains("instanceVirtualizedList"))
                .ToList();

            Assert.Equal(3, lists.Count);
            Assert.All(lists, list =>
            {
                if (list.Name == "ModCatalogList")
                    Assert.IsType<ModCatalogPanel>(list.ItemsPanel!.Build());
                else
                    Assert.Equal(1, Assert.IsType<VirtualizingStackPanel>(list.ItemsPanel!.Build()).CacheLength);
            });
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LongNewsArticleRealizesOnlyNearbyBlocksAndCanScrollToEnd()
    {
        const string url = "https://hytale.com/news/long-article";
        const int blockCount = 160;
        const string firstImage = "/article/first.png";
        const string lastImage = "/article/last.png";
        var imageHandler = new ImageRequestHandler();
        using var http = new HttpClient(imageHandler);
        var news = new Mock<IHytaleNewsClient>();
        news.Setup(client => client.GetNewsAsync(It.IsAny<int>()))
            .ReturnsAsync([new NewsItemResponse { Title = "Long article", Url = url }]);
        news.Setup(client => client.GetNewsArticleAsync(url)).ReturnsAsync(new NewsArticleResponse
        {
            Title = "Long article",
            Url = url,
            Content = Enumerable.Range(1, blockCount).Select(index => new NewsContentNode
            {
                Kind = "paragraph",
                Children = index is 1 or blockCount
                    ?
                    [
                        new NewsContentNode { Kind = "text", Text = $"Paragraph {index}" },
                        new NewsContentNode
                        {
                            Kind = "inline-image",
                            ImageUrl = "https://cdn.example.com" + (index == 1 ? firstImage : lastImage)
                        }
                    ]
                    : [new NewsContentNode { Kind = "text", Text = $"Paragraph {index}" }]
            }).ToList()
        });
        using var model = new NewsViewModel(news.Object, Mock.Of<IExternalUriLauncher>(), http, new StringLocalizer("en-US"));
        var view = new NewsView { DataContext = model };
        var window = new Window { Width = 1360, Height = 760, Content = view };

        try
        {
            window.Show();
            await model.LoadAsync();
            var elapsed = Stopwatch.StartNew();
            await model.FeaturedNews!.OpenCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            elapsed.Stop();

            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(control => control.Classes.Contains("newsArticleScroll") && control.IsEffectivelyVisible);
            var article = Assert.IsType<NewsArticleViewModel>(model.SelectedNewsArticle);
            var items = scroll.GetVisualDescendants().OfType<ItemsControl>()
                .Single(control => ReferenceEquals(control.ItemsSource, article.RenderedBlocks));
            Assert.Equal(blockCount, items.ItemCount);
            var realized = items.GetRealizedContainers().Count();
            TestContext.Current.TestOutputHelper?.WriteLine($"Article opened in {elapsed.ElapsedMilliseconds} ms with {realized} realized blocks.");
            Assert.InRange(realized, 1, 32);

            await AvaloniaTestWait.UntilAsync(() => article.Blocks[0].InlineImages[0].Image is not null);
            Assert.Equal([firstImage], imageHandler.Requests.ToArray());

            items.ScrollIntoView(blockCount - 1);
            await AvaloniaTestWait.UntilAsync(() => article.Blocks[^1].InlineImages[0].Image is not null);
            Assert.NotNull(items.ContainerFromIndex(blockCount - 1));
            Assert.Null(items.ContainerFromIndex(0));
            Assert.Equal([firstImage, lastImage], imageHandler.Requests.ToArray());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(960)]
    [InlineData(1360)]
    public async Task PatchNoteTextIsReadyInTheFirstLayoutAfterScrolling(int width)
    {
        const string url = "https://hytale.com/news/patch-notes";
        var news = new Mock<IHytaleNewsClient>();
        news.Setup(client => client.GetNewsAsync(It.IsAny<int>()))
            .ReturnsAsync([new NewsItemResponse { Title = "Patch notes", Url = url }]);
        news.Setup(client => client.GetNewsArticleAsync(url)).ReturnsAsync(new NewsArticleResponse
        {
            Url = url,
            Content = [new NewsContentNode
            {
                Kind = "ordered-list",
                Children = Enumerable.Range(1, 500).Select(index => new NewsContentNode
                {
                    Kind = "list-item",
                    Children =
                    [
                        new NewsContentNode { Kind = "text", Text = $"Change {index}" },
                        new NewsContentNode
                        {
                            Kind = "unordered-list",
                            Children = [new NewsContentNode
                            {
                                Kind = "list-item",
                                Children = [new NewsContentNode
                                {
                                    Kind = "bold",
                                    Children = [new NewsContentNode { Kind = "text", Text = $"Detail {index}" }]
                                }]
                            }]
                        }
                    ]
                }).ToList()
            }]
        });
        using var http = new HttpClient(new ImageRequestHandler());
        using var model = new NewsViewModel(news.Object, Mock.Of<IExternalUriLauncher>(), http, new StringLocalizer("ru-RU"));
        var view = new NewsView { DataContext = model };
        var window = new Window { Width = width, Height = 750, Content = view, RequestedThemeVariant = ThemeVariant.Light };
        try
        {
            window.Show();
            await model.LoadAsync();
            await model.FeaturedNews!.OpenCommand.ExecuteAsync(null);
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(control => control.Classes.Contains("newsArticleScroll") && control.IsEffectivelyVisible);
            var items = scroll.GetVisualDescendants().OfType<NewsArticleItemsControl>().Single();
            Assert.Equal(1_000, items.ItemCount);
            Assert.Equal("500.", model.SelectedNewsArticle!.Blocks[^2].ListMarker);
            foreach (var position in new[] { 0.0, 0.45, 0.95, 0.2, 0.0 })
            {
                scroll.Offset = new Vector(0, position * (scroll.Extent.Height - scroll.Viewport.Height));
                window.UpdateLayout();
                Assert.InRange(items.GetRealizedContainers().Count(), 1, 40);
                var rows = scroll.GetVisualDescendants().OfType<NewsRichTextBlock>()
                    .Where(row => row.IsEffectivelyVisible &&
                        row.TranslatePoint(new Point(0, row.Bounds.Height / 2), scroll) is { } point &&
                        point.Y >= 0 && point.Y < scroll.Viewport.Height)
                    .ToList();
                Assert.NotEmpty(rows);
                foreach (var row in rows)
                {
                    var item = Assert.IsType<NewsArticleBlockViewModel>(row.DataContext);
                    Assert.Equal("list-item", item.Kind);
                    var node = Assert.Single(item.Nodes);
                    Assert.Equal(node.Text ?? Assert.Single(node.Children).Text, row.Text ?? row.Inlines?.Text);
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(900)]
    [InlineData(1180)]
    public async Task DiscoveryReadsInstalledModsOffDispatcherAndLoadsRealizedRowImages(int width)
    {
        var uiReads = 0;
        var manager = new Mock<IModManager>();
        manager.Setup(service => service.GetInstanceInstalledMods(It.IsAny<string>()))
            .Returns(() =>
            {
                if (Dispatcher.UIThread.CheckAccess())
                    Interlocked.Increment(ref uiReads);
                return [];
            });
        manager.Setup(service => service.GetModCategoriesAsync()).ReturnsAsync([]);
        manager.Setup(service => service.SearchModsAsync(It.IsAny<string>(), It.IsAny<int>(), 24,
                It.IsAny<string[]>(), It.IsAny<int>(), 1))
            .ReturnsAsync(new ModSearchResult
            {
                TotalCount = 24,
                Mods = Enumerable.Range(1, 24).Select(index => new ModInfo
                {
                    Id = index.ToString(), Name = $"Catalog mod {index}",
                    IconUrl = $"https://cdn.example.com/mods/{index}.png"
                }).ToList()
            });

        var imageHandler = new ImageRequestHandler();
        using var http = new HttpClient(imageHandler);
        using var shell = MainWindowViewModelFactory.Create(http, modManager: manager.Object,
            remoteImageCache: new RemoteImageCache(http));
        var model = shell.Instances;
        var view = new InstancesView { DataContext = model };
        var window = new Window { Width = width, Height = 760, Content = view };
        try
        {
            window.Show();
            var instanceButton = view.GetVisualDescendants().OfType<Button>().First(button =>
                button.Classes.Contains("managerListItem") && button.DataContext is InstanceItemViewModel);
            new ButtonAutomationPeer(instanceButton).Invoke();
            await AvaloniaTestWait.UntilAsync(() =>
                !HorizontalPageSlide.For(view.FindControl<Grid>("InstancesContent")!).IsMoving);
            model.SelectInstanceSectionCommand.Execute("browse");
            ListBox? catalog = null;
            await AvaloniaTestWait.UntilAsync(() =>
            {
                catalog = view.GetVisualDescendants().OfType<ListBox>()
                    .FirstOrDefault(control => control.Name == "ModCatalogList" && control.IsEffectivelyVisible);
                return catalog?.GetRealizedContainers().Any() == true;
            });
            Assert.NotNull(catalog);
            var realized = catalog.GetRealizedContainers().Select(container => container.DataContext)
                .OfType<ModCatalogItemViewModel>().ToArray();
            await AvaloniaTestWait.UntilAsync(() => realized.All(item => item.Icon is not null));
            TestContext.Current.TestOutputHelper?.WriteLine($"Requested {imageHandler.Requests.Count} images before scrolling through 24 results.");

            Assert.Equal(0, Volatile.Read(ref uiReads));
            var last = model.ModCatalogItems[^1];
            Assert.Null(catalog.ContainerFromIndex(catalog.ItemCount - 1));
            Assert.DoesNotContain("/mods/24.png", imageHandler.Requests);

            var initialRows = catalog.GetRealizedContainers().ToArray();
            var detached = 0;
            foreach (var row in initialRows)
                row.DetachedFromVisualTree += (_, _) => detached++;

            catalog.ScrollIntoView(last);
            await AvaloniaTestWait.UntilAsync(() => last.Icon is not null);
            Assert.Contains("/mods/24.png", imageHandler.Requests);
            Assert.Null(catalog.ContainerFromIndex(0));
            Assert.Same(last, catalog.ContainerFromIndex(catalog.ItemCount - 1)!.DataContext);
            Assert.NotEmpty(catalog.GetRealizedContainers().Intersect(initialRows));
            Assert.Equal(0, detached);

            var section = view.FindControl<Grid>("InstanceSectionScreen")!;
            model.CloseInstanceSectionCommand.Execute(null);
            await AvaloniaTestWait.UntilAsync(() => !section.IsVisible);
            model.SelectInstanceSectionCommand.Execute("browse");
            await AvaloniaTestWait.UntilAsync(() => section.IsHitTestVisible);
            var scroll = catalog.GetVisualDescendants().OfType<ScrollViewer>().First();
            var visible = catalog.GetRealizedContainers().Where(row =>
                row.IsEffectivelyVisible && row.TranslatePoint(new Point(0, row.Bounds.Height / 2), scroll) is { } p &&
                p.Y >= 0 && p.Y < scroll.Viewport.Height).ToArray();
            Assert.True(visible.Length >= 3);
            Assert.Contains(visible, row => ReferenceEquals(row.DataContext, last));

            catalog.ScrollIntoView(0);
            window.UpdateLayout();
            Assert.Same(model.ModCatalogItems[0], catalog.ContainerFromIndex(0)!.DataContext);
            Assert.Null(catalog.ContainerFromIndex(catalog.ItemCount - 1));
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void RangeReplacementRaisesSingleResetNotification()
    {
        var collection = new ObservableRangeCollection<int>();
        var changes = new List<NotifyCollectionChangedEventArgs>();
        collection.CollectionChanged += (_, args) => changes.Add(args);

        collection.ReplaceRange(Enumerable.Range(0, 1_000));

        var change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Reset, change.Action);
        Assert.Equal(1_000, collection.Count);
    }

    private sealed class ImageRequestHandler : HttpMessageHandler
    {
        private static readonly byte[] Png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

        public ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) });
        }
    }
}

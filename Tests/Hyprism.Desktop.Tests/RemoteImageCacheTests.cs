// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using Hyprism.Core;
using Hyprism.Desktop.Platform;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class RemoteImageCacheTests
{
    [Theory]
    [InlineData("news", "News")]
    [InlineData("mods", "Mods")]
    [InlineData("mod-authors", "Mod-authors")]
    public async Task EncodedImagesAreReusedFromDiskAcrossRequestsAndRestarts(string category, string directoryName)
    {
        var appDirectory = Path.Combine(
            Path.GetTempPath(),
            $"hyprism-image-cache-{Guid.NewGuid():N}");

        try
        {
            var ct = TestContext.Current.CancellationToken;
            var imageDirectory = Path.Combine(appDirectory, "Cache", "Images", directoryName);
            const string url = "https://cdn.example.com/cover.png";
            var onlineHandler = new ImageHandler([1, 2, 3, 4]);
            using (var onlineClient = new HttpClient(onlineHandler))
            {
                var cache = new RemoteImageCache(
                    onlineClient,
                    new AppPathConfiguration(appDirectory));
                Assert.Equal([1, 2, 3, 4], await cache.GetBytesAsync(url, category, ct));
                var file = Assert.Single(Directory.EnumerateFiles(imageDirectory, "*.bin"));
                await File.WriteAllBytesAsync(file, new byte[] { 4, 3, 2, 1 }, ct);
                Assert.Equal([4, 3, 2, 1], await cache.GetBytesAsync(url, category, ct));
            }

            Assert.Equal(1, onlineHandler.Requests);

            var offlineHandler = new ImageHandler(null);
            using var offlineClient = new HttpClient(offlineHandler);
            var restartedCache = new RemoteImageCache(
                offlineClient,
                new AppPathConfiguration(appDirectory));

            Assert.Equal([4, 3, 2, 1], await restartedCache.GetBytesAsync(url, category, ct));
            Assert.Equal(0, offlineHandler.Requests);
        }
        finally
        {
            if (Directory.Exists(appDirectory))
                Directory.Delete(appDirectory, recursive: true);
        }
    }

    [Fact]
    public void LegacyImageCacheIsMigratedAndCategoryNamesAreCapitalized()
    {
        var appDirectory = Path.Combine(
            Path.GetTempPath(),
            $"hyprism-image-cache-migration-{Guid.NewGuid():N}");

        try
        {
            var legacyNewsDirectory = Path.Combine(
                appDirectory,
                "Cache",
                "RemoteImages",
                "news");
            var legacyGithubDirectory = Path.Combine(
                appDirectory,
                "Cache",
                "RemoteImages",
                "github");
            Directory.CreateDirectory(legacyNewsDirectory);
            Directory.CreateDirectory(legacyGithubDirectory);
            File.WriteAllBytes(Path.Combine(legacyNewsDirectory, "cover.bin"), [1, 2]);
            File.WriteAllBytes(Path.Combine(legacyGithubDirectory, "avatar.bin"), [3, 4]);

            using var client = new HttpClient(new ImageHandler(null));
            _ = new RemoteImageCache(client, new AppPathConfiguration(appDirectory));

            Assert.True(File.Exists(Path.Combine(
                appDirectory,
                "Cache",
                "Images",
                "News",
                "cover.bin")));
            Assert.True(File.Exists(Path.Combine(
                appDirectory,
                "Cache",
                "Images",
                "Github",
                "avatar.bin")));
            Assert.False(Directory.Exists(Path.Combine(
                appDirectory,
                "Cache",
                "RemoteImages")));
        }
        finally
        {
            if (Directory.Exists(appDirectory))
                Directory.Delete(appDirectory, recursive: true);
        }
    }

    private sealed class ImageHandler(byte[]? payload) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            if (payload is null)
                throw new HttpRequestException("Network access was not expected");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
                RequestMessage = request
            });
        }
    }
}

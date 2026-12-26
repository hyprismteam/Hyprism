// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core;
using Hyprism.Core.Accounts;
using Hyprism.Core.Application.Progress;
using Hyprism.Core.Game.Download;
using Hyprism.Core.Game;
using Hyprism.Core.Game.Instances;
using Hyprism.Core.Game.Launch;
using Hyprism.Core.Game.Patching;
using Hyprism.Core.Game.Versions;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Models;

namespace Hyprism.Core.Tests.Game;

public sealed class GameInstallationWorkflowTests : IDisposable
{
    private readonly string _temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"HyprismGameInstallationWorkflowTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task ReusesAnExtractedBuildAndPatchesInPrivateBeforeReplacingAnInstance()
    {
        Directory.CreateDirectory(_temporaryDirectory);
        var config = new Mock<IConfigStore>();
        config.SetupGet(store => store.Configuration).Returns(new Config());
        var instances = new InstanceRepository(_temporaryDirectory, config.Object);
        var first = instances.CreateInstanceMeta("release", 42);
        var second = instances.CreateInstanceMeta("release", 42);
        var firstPath = instances.GetInstancePathById(first.Id)!;
        var secondPath = instances.GetInstancePathById(second.Id)!;
        var javaPath = Path.Combine(_temporaryDirectory, "java");
        File.WriteAllText(javaPath, "");

        var runtime = new Mock<IRuntimeProvisioner>();
        runtime.Setup(service => service.GetJavaPath()).Returns(javaPath);
        var versions = new Mock<IGameVersionCatalog>();
        versions.Setup(catalog => catalog.GetVersionListAsync("release", It.IsAny<CancellationToken>()))
            .ReturnsAsync([42, 43]);
        versions.Setup(catalog => catalog.RefreshAndGetVersionEntryAsync("release", 42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CachedVersionEntry { Version = 42, PwrUrl = "https://game-patches.hytale.com/example?verify=test" });

        var client = OperatingSystem.IsMacOS() ? Path.Combine("Client", "Hytale.app", "Contents", "MacOS", "HytaleClient") :
            Path.Combine("Client", OperatingSystem.IsWindows() ? "HytaleClient.exe" : "HytaleClient");
        var butler = new Mock<IButlerClient>();
        butler.Setup(service => service.ApplyPwrAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Action<int, string>>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string path, Action<int, string> _, CancellationToken _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(path, client))!);
                Directory.CreateDirectory(Path.Combine(path, "Server"));
                File.WriteAllText(Path.Combine(path, client), "pristine client");
                File.WriteAllText(Path.Combine(path, "Assets.zip"), "assets 42");
                File.WriteAllText(Path.Combine(path, "Server", "Server.aot"), "pristine cache");
            });

        var downloader = new Mock<IFileDownloader>();
        downloader.Setup(service => service.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Action<int, long, long>>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string path, Action<int, long, long> _, CancellationToken _) => File.WriteAllText(path, "test PWR"));

        var failPatch = true;
        var patches = new Mock<IPatchManager>();
        patches.Setup(service => service.ApplyDifferentialUpdateAsync(It.IsAny<string>(), "release", 42, 43, It.IsAny<CancellationToken>()))
            .Returns((string path, string _, int _, int _, CancellationToken _) =>
            {
                File.WriteAllText(Path.Combine(path, "Assets.zip"), "assets 43");
                return failPatch ? Task.FromException(new IOException("Test Butler interruption")) : Task.CompletedTask;
            });

        using var httpClient = new HttpClient();
        using var workflow = new GameInstallationWorkflow(config.Object, instances, versions.Object, runtime.Object,
            butler.Object, downloader.Object, Mock.Of<IProgressReporter>(), patches.Object, Mock.Of<IGameLauncher>(),
            httpClient, new AppPathConfiguration(_temporaryDirectory));

        var firstInstallation = await workflow.DownloadAndLaunchInstanceAsync(first.Id);
        Assert.True(firstInstallation.Success, firstInstallation.Error);
        File.WriteAllText(Path.Combine(firstPath, client), "patched client");
        File.WriteAllText(Path.Combine(firstPath, "Server", "Server.aot"), "instance cache");
        var secondInstallation = await workflow.DownloadAndLaunchInstanceAsync(second.Id);
        Assert.True(secondInstallation.Success, secondInstallation.Error);
        Assert.Equal("pristine client", File.ReadAllText(Path.Combine(secondPath, client)));
        Assert.Equal("pristine cache", File.ReadAllText(Path.Combine(secondPath, "Server", "Server.aot")));
        downloader.Verify(service => service.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<Action<int, long, long>>(), It.IsAny<CancellationToken>()), Times.Once);

        var userDataPath = instances.GetInstanceUserDataPath(secondPath);
        Directory.CreateDirectory(userDataPath);
        File.WriteAllText(Path.Combine(userDataPath, "save.txt"), "world");
        Assert.True(instances.ChangeInstanceVersion(second.Id, "release", 43));
        Assert.False((await workflow.DownloadAndLaunchInstanceAsync(second.Id)).Success);
        Assert.Equal("assets 42", File.ReadAllText(Path.Combine(secondPath, "Assets.zip")));
        Assert.Equal(42, instances.GetInstanceMeta(secondPath)!.InstalledVersion);

        failPatch = false;
        var update = await workflow.DownloadAndLaunchInstanceAsync(second.Id);
        Assert.True(update.Success, update.Error);
        Assert.Equal("assets 42", File.ReadAllText(Path.Combine(firstPath, "Assets.zip")));
        Assert.Equal("assets 43", File.ReadAllText(Path.Combine(secondPath, "Assets.zip")));
        Assert.Equal("world", File.ReadAllText(Path.Combine(userDataPath, "save.txt")));
        Assert.Equal(0, instances.GetInstanceMeta(secondPath)!.PendingVersion);

        var cachedBuild = Path.Combine(instances.GetInstanceRoot(), ".versions",
            $"{LauncherUtilities.GetOS()}-{LauncherUtilities.GetArch()}", "release", "42");
        Assert.True(Directory.Exists(cachedBuild));
        Assert.True(instances.DeleteGameById(first.Id));
        Assert.False(Directory.Exists(cachedBuild));
        Assert.Equal("assets 43", File.ReadAllText(Path.Combine(secondPath, "Assets.zip")));
    }

    [Fact]
    public async Task DownloadAndLaunchInstanceAsync_InstalledFixedVersionSkipsVersionCatalog()
    {
        Directory.CreateDirectory(_temporaryDirectory);
        var instanceId = "release-instance";
        var instancePath = Path.Combine(_temporaryDirectory, "Instances", instanceId);
        var javaPath = Path.Combine(_temporaryDirectory, "java.exe");
        File.WriteAllText(javaPath, string.Empty);

        var instance = new InstanceInfo
        {
            Id = instanceId,
            Name = "Release v42",
            Branch = "release",
            Version = 42,
            IsInstalled = true
        };
        var meta = new InstanceMeta
        {
            Id = instanceId,
            Name = instance.Name,
            Branch = instance.Branch,
            Version = instance.Version,
            InstalledVersion = instance.Version,
            CreatedAt = DateTime.UtcNow
        };

        var config = new Mock<IConfigStore>();
        config.SetupGet(store => store.Configuration).Returns(new Config());

        var instances = new Mock<IInstanceRepository>();
        instances.Setup(repository => repository.FindInstanceById(instanceId)).Returns(instance);
        instances.Setup(repository => repository.GetInstancePathById(instanceId)).Returns(instancePath);
        instances.Setup(repository => repository.IsClientPresent(instancePath)).Returns(true);
        instances.Setup(repository => repository.GetInstanceMeta(instancePath)).Returns(meta);

        var progress = new Mock<IProgressReporter>();
        progress.Setup(reporter => reporter.BeginOperation(instanceId)).Returns(Mock.Of<IDisposable>());

        var runtime = new Mock<IRuntimeProvisioner>();
        runtime.Setup(provisioner => provisioner.GetJavaPath()).Returns(javaPath);
        runtime.Setup(provisioner => provisioner.EnsureVCRedistInstalledAsync(
                It.IsAny<Action<int, string>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var launcher = new Mock<IGameLauncher>();
        launcher.Setup(game => game.LaunchGameAsync(
                instancePath,
                "release",
                It.IsAny<AuthUriPresenter?>(),
                instanceId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var versions = new Mock<IGameVersionCatalog>();
        var butler = new Mock<IButlerClient>();
        var downloader = new Mock<IFileDownloader>();
        var patches = new Mock<IPatchManager>();

        using var workflow = new GameInstallationWorkflow(
            config.Object,
            instances.Object,
            versions.Object,
            runtime.Object,
            butler.Object,
            downloader.Object,
            progress.Object,
            patches.Object,
            launcher.Object,
            new HttpClient(),
            new AppPathConfiguration(_temporaryDirectory));

        var result = await workflow.DownloadAndLaunchInstanceAsync(instanceId);

        Assert.True(result.Success);
        versions.Verify(
            catalog => catalog.GetVersionListAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        launcher.Verify(game => game.LaunchGameAsync(
                instancePath,
                "release",
                It.IsAny<AuthUriPresenter?>(),
                instanceId,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryDirectory))
            Directory.Delete(_temporaryDirectory, true);
    }
}

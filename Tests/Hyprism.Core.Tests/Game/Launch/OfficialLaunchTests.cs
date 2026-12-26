// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core.Accounts;
using Hyprism.Core.Application.Ports;
using Hyprism.Core.Application.Progress;
using Hyprism.Core.Game.Assets;
using Hyprism.Core.Game.Instances;
using Hyprism.Core.Game.Launch;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Models;

namespace Hyprism.Core.Tests.Game.Launch;

public sealed class OfficialLaunchTests
{
    [Fact]
    public async Task OfficialLaunchReleasesTheGateAfterAnAsynchronousAuthenticationFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hyprism-launch-{Guid.NewGuid():N}");
        var clientPath = OperatingSystem.IsMacOS() ? Path.Combine(root, "Client", "Hytale.app", "Contents", "MacOS", "HytaleClient") :
            Path.Combine(root, "Client", OperatingSystem.IsWindows() ? "HytaleClient.exe" : "HytaleClient");
        Directory.CreateDirectory(Path.GetDirectoryName(clientPath)!);
        File.WriteAllText(clientPath, "test client");

        var signInStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signIn = new TaskCompletionSource<HytaleAuthSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var originalError = new InvalidOperationException("Test authentication error");
        var auth = new Mock<IHytaleAuthenticator>();
        auth.Setup(service => service.EnsureFreshSessionForLaunchAsync()).Returns(() =>
        {
            signInStarted.TrySetResult();
            return signIn.Task;
        });
        var profile = new Profile { Id = "official", Name = "Player", UUID = Guid.NewGuid().ToString(), IsOfficial = true };
        var profiles = new Mock<IProfileManager>();
        profiles.Setup(service => service.GetProfiles()).Returns([profile]);
        var tracker = new Mock<IGameProcessTracker>();
        tracker.Setup(service => service.TakeProcessesExitedWhileUnavailable()).Returns([]);
        var config = new Mock<IConfigStore>();
        config.SetupGet(store => store.Configuration).Returns(new Config { SelectedProfileId = profile.Id });
        using var client = new HttpClient();
        var launcher = new GameLauncher(config.Object,
            Mock.Of<IRuntimeProvisioner>(), Mock.Of<IInstanceRepository>(), tracker.Object,
            Mock.Of<IProgressReporter>(), Mock.Of<IDiscordPresence>(), Mock.Of<ISkinRepository>(),
            Mock.Of<IAvatarCache>(), client, auth.Object, Mock.Of<IGpuProvider>(), new AppPathConfiguration(root),
            profiles.Object, Mock.Of<IProfileRepository>(), Mock.Of<ILocalNodeServiceFactory>());

        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var launch = launcher.LaunchGameAsync(root, "release", ct: ct.Token);
        try
        {
            await signInStarted.Task.WaitAsync(ct.Token);

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct.Token);
            var concurrentLaunch = launcher.LaunchGameAsync(root, "release", ct: waiting.Token);
            Assert.False(concurrentLaunch.IsCompleted);
            waiting.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => concurrentLaunch);
            auth.Verify(service => service.EnsureFreshSessionForLaunchAsync(), Times.Once);

            signIn.SetException(originalError);
            Assert.Same(originalError, await Assert.ThrowsAsync<InvalidOperationException>(() => launch));
            Assert.Same(originalError, await Assert.ThrowsAsync<InvalidOperationException>(
                () => launcher.LaunchGameAsync(root, "release", ct: ct.Token)));
        }
        finally
        {
            signIn.TrySetCanceled(ct.Token);
            Directory.Delete(root, recursive: true);
        }
    }
}

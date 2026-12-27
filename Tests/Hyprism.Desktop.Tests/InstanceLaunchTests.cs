// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia.Headless.XUnit;
using Hyprism.Core;
using Hyprism.Core.Accounts;
using Hyprism.Core.Application.Progress;
using Hyprism.Core.Game;
using Hyprism.Core.Game.Instances;
using Hyprism.Core.Game.Launch;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Models;
using Hyprism.Desktop.Localization;
using Hyprism.Desktop.Platform;
using Hyprism.Desktop.Screens.Instances;
using Hyprism.Desktop.Screens.News;
using Hyprism.Desktop.Screens.Settings;
using Hyprism.Desktop.Shell;
using Moq;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class InstanceLaunchTests
{
    [Fact]
    public void LaunchFlagRequiresOneIdAndPreservesOrdinaryStartup()
    {
        Assert.Equal(DesktopCommand.Open, DesktopCommandLine.Parse([], out var ordinary));
        Assert.Equal(default, ordinary);
        Assert.Equal(DesktopCommand.Launch, DesktopCommandLine.Parse(["--launch", "instance-1"], out var request));
        Assert.Equal(new DesktopRequest("instance-1"), request);
        Assert.Equal(DesktopCommand.Launch, DesktopCommandLine.Parse(["--launch=instance-2"], out request));
        Assert.Equal(new DesktopRequest("instance-2"), request);
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch="], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch", " "], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch", "../other"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch", "--launch"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch", "first", "second"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch", new string('a', 256)], out _));
    }

    [Fact]
    public void ProfileCanBeSelectedAloneOrWithOneInstanceInEitherOrder()
    {
        Assert.Equal(DesktopCommand.Open, DesktopCommandLine.Parse(["--profile", "one"], out var request));
        Assert.Equal(new DesktopRequest(ProfileId: "one"), request);
        Assert.Equal(DesktopCommand.Launch, DesktopCommandLine.Parse(["--profile=one", "--launch", "two"], out request));
        Assert.Equal(new DesktopRequest("two", "one"), request);
        Assert.Equal(DesktopCommand.Launch, DesktopCommandLine.Parse(["--launch=two", "--profile", "one"], out request));
        Assert.Equal(new DesktopRequest("two", "one"), request);
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--profile"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--profile="], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--profile", "../other"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--profile=one", "--profile=two"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--profile=one", "--current-profile"], out _));
        Assert.Equal(DesktopCommand.Invalid, DesktopCommandLine.Parse(["--launch=one", "--launch=two"], out _));
    }

    [Fact]
    public async Task SameDataDirectoryForwardsBeforeStartupAndReleasesOnExit()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        using (var primary = new DesktopRequests(path, new DesktopRequest("cold", "one")))
        {
            using var other = new DesktopRequests(path + "-other");
            using var client = new DesktopRequests(Path.Combine(path, "."));
            Assert.True(primary.IsPrimary);
            Assert.True(other.IsPrimary);
            Assert.False(client.IsPrimary);

            await client.ForwardAsync(new DesktopRequest("warm"));
            await client.ForwardAsync(new DesktopRequest("again", "two"));
            await client.ForwardAsync(new DesktopRequest(ProfileId: "three"));
            await client.ForwardAsync(default);

            Assert.True(primary.Reader.TryRead(out var first));
            Assert.Equal(new DesktopRequest("cold", "one"), first);
            Assert.True(primary.Reader.TryRead(out var second));
            Assert.Equal(new DesktopRequest("warm"), second);
            Assert.True(primary.Reader.TryRead(out var third));
            Assert.Equal(new DesktopRequest("again", "two"), third);
            Assert.True(primary.Reader.TryRead(out var fourth));
            Assert.Equal(new DesktopRequest(ProfileId: "three"), fourth);
            Assert.True(primary.Reader.TryRead(out var activate));
            Assert.Equal(default, activate);
            Assert.False(other.Reader.TryRead(out _));
        }

        using var restarted = new DesktopRequests(path);
        Assert.True(restarted.IsPrimary);
    }

    [AvaloniaFact]
    public async Task RequestedProfileIsSavedAndSessionReloadedBeforeLaunchingOnlyTheRequestedInstance()
    {
        var data = Directory.CreateTempSubdirectory("hyprism-cli-launch-");
        try
        {
            var appDir = data.FullName;
            var config = new JsonConfigStore(appDir);
            var target = new InstanceInfo { Id = "survival", Name = "Survival", Version = 20 };
            var instances = new Mock<IInstanceRepository>();
            instances.Setup(service => service.GetCachedInstances()).Returns([target]);
            instances.Setup(service => service.GetInstancePathById(target.Id)).Returns(appDir);
            instances.Setup(service => service.IsClientPresent(appDir)).Returns(true);
            var profiles = new JsonProfileRepository(new AppPathConfiguration(appDir), config,
                Mock.Of<ISkinRepository>(), instances.Object, Mock.Of<IUserIdentityProvider>());
            var first = profiles.CreateProfile("First", Guid.NewGuid().ToString())!;
            var second = profiles.CreateProfile("Second", Guid.NewGuid().ToString(), isOfficial: true)!;
            var auth = new Mock<IHytaleAuthenticator>();
            var launcher = new Mock<IGameLaunchCoordinator>();
            var process = new Mock<IGameProcessTracker>();
            var events = new List<string>();
            auth.Setup(service => service.ReloadSessionForCurrentProfile())
                .Callback(() => events.Add("session " + profiles.GetSelectedProfileId()));
            launcher.Setup(service => service.LaunchAsync(target.Id, It.IsAny<AuthUriPresenter?>()))
                .Callback(() => events.Add("launch " + JsonConfigStore.ReadExisting(appDir)?.SelectedProfileId))
                .Returns(Task.CompletedTask);
            using var http = new HttpClient();
            using var vm = new MainWindowViewModel(instances.Object, Mock.Of<IProfileManager>(), profiles,
                launcher.Object, Mock.Of<IGameInstallationWorkflow>(), process.Object, Mock.Of<IProgressReporter>(),
                Mock.Of<IDesktopSettingsStore>(), Mock.Of<IHytaleNewsClient>(), Mock.Of<IExternalUriLauncher>(),
                http, new StringLocalizer("ru-RU"), authenticator: auth.Object);

            await vm.HandleRequestAsync(new DesktopRequest("missing", second.Id));
            Assert.Contains("missing", vm.Instances.InstanceActionError);
            await vm.HandleRequestAsync(new DesktopRequest(target.Id, second.UUID));
            Assert.Contains(second.UUID, vm.Profiles.StatusMessage);
            vm.Profiles.BeginEditingCommand.Execute(null);
            vm.Profiles.EditName = "Unsaved";
            await vm.HandleRequestAsync(new DesktopRequest(target.Id, second.Id));
            Assert.True(vm.Profiles.IsEditing);
            Assert.Equal("Unsaved", vm.Profiles.EditName);
            vm.Profiles.CancelEditingCommand.Execute(null);
            process.Setup(service => service.IsInstanceRunning(target.Id)).Returns(true);
            await vm.HandleRequestAsync(new DesktopRequest(target.Id, second.Id));
            Assert.Empty(events);
            Assert.Equal(first.Id, profiles.GetSelectedProfileId());

            process.Setup(service => service.IsInstanceRunning(target.Id)).Returns(false);
            await vm.HandleRequestAsync(new DesktopRequest(target.Id, second.Id.ToUpperInvariant()));
            Assert.Equal(["session " + second.Id, "launch " + second.Id], events);
            Assert.Equal("sessions.hytale.com", JsonConfigStore.ReadExisting(appDir)?.AuthDomain);
            Assert.Equal(second.Name, vm.UserName);
            Assert.True(vm.IsInstances);

            await vm.HandleRequestAsync(new DesktopRequest(ProfileId: first.Id));
            await vm.HandleRequestAsync(new DesktopRequest(ProfileId: first.Id));
            Assert.True(vm.IsProfiles);
            Assert.Equal(first.Id, vm.Profiles.SelectedProfile?.Id);
            Assert.Equal(first.Id, JsonConfigStore.ReadExisting(appDir)?.SelectedProfileId);
            Assert.Equal(["session " + second.Id, "launch " + second.Id, "session " + first.Id], events);
            launcher.Verify(service => service.LaunchAsync(It.IsAny<string?>(), It.IsAny<AuthUriPresenter?>()), Times.Once);
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SwitchFailureNeverLaunchesWithThePreviousProfile()
    {
        using var http = new HttpClient();
        using var vm = MainWindowViewModelFactory.Create(http, language: "ru-RU");
        var target = vm.Profiles.Profiles.Single(item => !item.IsActive);
        var original = vm.Profiles.ActiveProfile;

        await vm.HandleRequestAsync(new DesktopRequest("instance-aurora", target.Id));

        Assert.True(vm.IsProfiles);
        Assert.Contains("Не удалось сменить профиль", vm.Profiles.StatusMessage);
        Assert.Equal(original?.Id, vm.Profiles.ActiveProfile?.Id);
        Assert.False(vm.Instances.IsActivityVisible);
    }

    [AvaloniaFact]
    public async Task LaunchByIdUsesNormalLoginAndNeverTogglesAnActiveGame()
    {
        var selected = new InstanceInfo { Id = "first", Name = "First", Version = 19 };
        var requested = new InstanceInfo { Id = "other", Name = "Other", Version = 20 };
        var instances = new Mock<IInstanceRepository>();
        instances.Setup(service => service.GetCachedInstances()).Returns([selected, requested]);
        instances.Setup(service => service.GetSelectedInstance()).Returns(selected);
        instances.Setup(service => service.GetInstancePathById(requested.Id)).Returns("other-path");
        instances.Setup(service => service.IsClientPresent("other-path")).Returns(true);
        var launcher = new Mock<IGameLaunchCoordinator>();
        var workflow = new Mock<IGameInstallationWorkflow>();
        var process = new Mock<IGameProcessTracker>();
        var browser = Mock.Of<IExternalUriLauncher>();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        launcher.Setup(service => service.LaunchAsync(requested.Id, It.IsAny<AuthUriPresenter?>()))
            .Returns(completion.Task);
        using var http = new HttpClient();
        using var vm = new InstancesViewModel(instances.Object, launcher.Object, workflow.Object, process.Object,
            Mock.Of<IProgressReporter>(), browser, http, new StringLocalizer("en-US"));

        await vm.LaunchInstanceAsync("missing");
        Assert.Contains("missing", vm.InstanceActionError);
        Assert.Equal("First", vm.ManagedInstanceName);
        launcher.Verify(service => service.LaunchAsync(It.IsAny<string?>(), It.IsAny<AuthUriPresenter?>()), Times.Never);

        var pending = vm.LaunchInstanceAsync("other");
        Assert.Null(vm.InstanceActionError);
        Assert.True(vm.IsManagedInstanceActionActive);
        Assert.Equal("Other", vm.ManagedInstanceName);
        vm.ArmManagedInstanceCancellation();
        await vm.LaunchInstanceAsync("other");
        process.Setup(service => service.IsInstanceRunning(requested.Id)).Returns(true);
        completion.SetResult();
        await pending;
        await vm.LaunchInstanceAsync("other");

        launcher.Verify(service => service.LaunchAsync(requested.Id, browser.LaunchAsync), Times.Once);
        launcher.Verify(service => service.LaunchAsync(It.IsAny<string?>(), It.IsAny<AuthUriPresenter?>()), Times.Once);
        instances.Verify(service => service.SetSelectedInstance(It.IsAny<string>()), Times.Never);
        process.Verify(service => service.ExitGame(It.IsAny<string>()), Times.Never);
        workflow.Verify(service => service.CancelDownload(It.IsAny<string>()), Times.Never);
        workflow.Verify(service => service.DownloadAndLaunchInstanceAsync(
            It.IsAny<string>(), It.IsAny<AuthUriPresenter?>()), Times.Never);
    }

    [AvaloniaFact]
    public async Task UninstalledInstanceUsesTheRegularInstallAndLaunchAction()
    {
        var target = new InstanceInfo { Id = "missing-client", Name = "Survival", Version = 20 };
        var instances = new Mock<IInstanceRepository>();
        instances.Setup(service => service.GetCachedInstances()).Returns([target]);
        var workflow = new Mock<IGameInstallationWorkflow>();
        var browser = Mock.Of<IExternalUriLauncher>();
        workflow.Setup(service => service.DownloadAndLaunchInstanceAsync(target.Id, browser.LaunchAsync))
            .ReturnsAsync(new DownloadProgress { Success = true });
        using var http = new HttpClient();
        using var vm = new InstancesViewModel(instances.Object, Mock.Of<IGameLaunchCoordinator>(), workflow.Object,
            Mock.Of<IGameProcessTracker>(), Mock.Of<IProgressReporter>(), browser, http, new StringLocalizer("en-US"));

        await vm.LaunchInstanceAsync(target.Id);

        Assert.Null(vm.InstanceActionError);
        workflow.Verify(service => service.DownloadAndLaunchInstanceAsync(target.Id, browser.LaunchAsync), Times.Once);
    }

    [Fact]
    public async Task SavedShortcutPassesTheIdAndKeepsTheNameOutOfTheCommand()
    {
        var picker = new Mock<IFilePicker>();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + InstanceShortcut.Extension);
        picker.Setup(service => service.SaveFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync(path);
        try
        {
            await InstanceShortcut.SaveAsync(picker.Object, "Survival\nExec=another", "instance-1", "Create shortcut");
            Assert.True(File.Exists(path));
            if (OperatingSystem.IsWindows())
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
                string arguments = shell.CreateShortcut(path).Arguments;
                Assert.EndsWith("--launch instance-1", arguments);
                Assert.DoesNotContain("Survival", arguments);
            }
            else
            {
                var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
                Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
                var command = Assert.Single(text.Split('\n'), line => line.StartsWith("Exec=") || line.StartsWith("exec "));
                Assert.EndsWith("--launch instance-1", command);
                Assert.DoesNotContain("Survival", command);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ShortcutQuotesLauncherPathsWithSpacesAndSpecialCharacters()
    {
        var desktop = InstanceShortcut.BuildDesktopEntry(["/opt/My $Game/100%"], "Survival", "one");
        Assert.Contains("Exec=env \"/opt/My \\\\$Game/100%%\" --launch one", desktop);
        var mac = InstanceShortcut.BuildMacCommand(["/Applications/Dan's Launcher"], "one");
        Assert.Contains("exec '/Applications/Dan'\\''s Launcher' --launch one", mac);
    }
}

// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Avalonia;
using Avalonia.Skia;
using Avalonia.X11;
using Hyprism.Desktop.Integrations.GitHub;
using Hyprism.Desktop.Screens.News;
using Hyprism.Desktop.Screens.Settings;
using Hyprism.Desktop.Integrations.Discord;
using Hyprism.Desktop.Platform;
using Hyprism.Core;
using Hyprism.Core.Accounts;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Application.Ports;
using Hyprism.Core.Game.Launch;
using Hyprism.LocalNode;
using Microsoft.Extensions.DependencyInjection;

namespace Hyprism.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var command = DesktopCommandLine.Parse(args, out var request);
        if (command is not (DesktopCommand.Open or DesktopCommand.Launch))
            return DesktopCommandLine.Run(command);

        var appDir = LauncherUtilities.GetEffectiveAppDir();
        if (request.ProfileId is { } profileId && !DesktopCommandLine.CheckProfile(appDir, profileId))
            return 1;
        using var requests = new DesktopRequests(appDir, request);
        if (!requests.IsPrimary)
        {
            try
            {
                requests.ForwardAsync(request).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                DesktopCommandLine.ReportError("cli.forwardError");
                return 1;
            }
        }

        Logger.CaptureOriginalConsole();
        LauncherUserAgent.ConfigureVersion(DesktopApplicationInfo.Version);
        DesktopRuntime.Services = Bootstrapper.Initialize(services =>
        {
            services.AddSingleton(requests);
            services.AddSingleton<DesktopSettingsStore>();
            services.AddSingleton<IDesktopSettingsStore>(provider =>
                provider.GetRequiredService<DesktopSettingsStore>());
            services.AddSingleton<HytaleNewsClient>();
            services.AddSingleton<IHytaleNewsClient>(provider =>
                provider.GetRequiredService<HytaleNewsClient>());
            services.AddSingleton<GitHubClient>();
            services.AddSingleton<IGitHubClient>(provider =>
                provider.GetRequiredService<GitHubClient>());
            services.AddSingleton<RemoteImageCache>();
            services.AddSingleton<DiscordPresence>();
            services.AddSingleton<IDiscordPresence>(provider =>
                provider.GetRequiredService<DiscordPresence>());
            services.AddSingleton<GpuProvider>();
            services.AddSingleton<IGpuProvider>(provider =>
                provider.GetRequiredService<GpuProvider>());
            services.AddSingleton<LocalNodeServiceFactory>();
            services.AddSingleton<ILocalNodeServiceFactory>(provider =>
                provider.GetRequiredService<LocalNodeServiceFactory>());
            services.AddSingleton<IOAuthCallbackPageRenderer>(
                provider => new OAuthCallbackPageRenderer(
                    provider.GetRequiredService<IDesktopSettingsStore>()));
        });

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseWaylandWithFallback()
            .With(new WaylandPlatformOptions { AppId = "io.github.hyprismteam.Hyprism" })
#pragma warning disable AVALONIA_X11_CSD
            .With(new X11PlatformOptions
            {
                EnableDrawnDecorations = true
            })
#pragma warning restore AVALONIA_X11_CSD
            .With(DesktopRenderOptions.CreateWin32Options())
            .With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = 256 * 1024 * 1024
            });
}

internal static class DesktopRuntime
{
    public static IServiceProvider Services { get; set; } = null!;
}

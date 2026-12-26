// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core.Application.Progress;
using Hyprism.Core.Game.Instances;
using Hyprism.Core.Game.Launch;
using Hyprism.Core.Accounts;
using Hyprism.Core.Infrastructure;

namespace Hyprism.Core.Game;

/// <summary>
/// UI-neutral entry point for the complete game launch workflow.
/// </summary>
public sealed class GameLaunchCoordinator(
    IGameInstallationWorkflow gameSession,
    IGameProcessTracker processService,
    IInstanceRepository instances,
    IProgressReporter progress) : IGameLaunchCoordinator
{
    private readonly HashSet<string> _launchingInstanceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _launchLock = new();
    private const int ExitSuccess = 0;
    private const int ErrorNotInstalled = 11;
    private const int ErrorDownloadFailed = 12;
    private const int ErrorLaunchFailed = 13;
    private const int ErrorMirrorUnreachable = 14;

    /// <inheritdoc/>
    public event EventHandler<LaunchFailedEventArgs>? LaunchFailed;

    /// <inheritdoc/>
    public async Task LaunchAsync(
        string? instanceId = null,
        AuthUriPresenter? authorizationUriPresenter = null)
    {
        // Install and update remain separate UI actions, so this operation launches
        // only an instance whose selected version is already installed.
        var selectedInstance = string.IsNullOrWhiteSpace(instanceId)
            ? instances.GetSelectedInstance()
            : instances.FindInstanceById(instanceId);
        using var operation = selectedInstance is null
            ? null
            : progress.BeginOperation(selectedInstance.Id);
        if (selectedInstance != null)
        {
            if (processService.IsInstanceRunning(selectedInstance.Id))
            {
                Logger.Warning("Game", $"Game launch request ignored - instance {selectedInstance.Id} is already running");
                return;
            }

            var versionPath = instances.GetInstancePathById(selectedInstance.Id);
            if (!string.IsNullOrEmpty(versionPath) && !instances.IsClientPresent(versionPath) &&
                !GameBuildStore.HasPendingPlacement(versionPath))
            {
                Logger.Warning("Game", $"Instance {selectedInstance.Id} has no game client installed");
                progress.ReportError(
                    "launch",
                    "Game not installed",
                    $"Instance '{selectedInstance.Name}' has no game installed. Click UPDATE to install.",
                    selectedInstance.Id);
                return;
            }

            lock (_launchLock)
            {
                if (!_launchingInstanceIds.Add(selectedInstance.Id))
                {
                    Logger.Warning("Game", $"Game launch request ignored - instance {selectedInstance.Id} is already being prepared");
                    return;
                }
            }
        }

        Logger.Info("Game", "Game launch requested");

        try
        {
            var result = string.IsNullOrWhiteSpace(instanceId)
                ? await gameSession.DownloadAndLaunchAsync(authorizationUriPresenter)
                : await gameSession.DownloadAndLaunchInstanceAsync(instanceId, authorizationUriPresenter);

            if (result.Cancelled || string.Equals(result.Error, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                RaiseLaunchFailed(selectedInstance?.Id, ExitSuccess);
                return;
            }

            if (!result.Success)
            {
                var exitCode = DetermineExitCodeForError(result.Error);
                progress.ReportError(
                    "download",
                    "Failed to install game",
                    result.Error ?? "Unknown error",
                    selectedInstance?.Id);
                RaiseLaunchFailed(selectedInstance?.Id, exitCode);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Game", $"Game launch failed: {ex.Message}");
            progress.ReportError("download", "Failed to install game", ex.ToString(), selectedInstance?.Id);
            RaiseLaunchFailed(selectedInstance?.Id, ErrorLaunchFailed);
        }
        finally
        {
            if (selectedInstance is not null)
            {
                lock (_launchLock)
                    _launchingInstanceIds.Remove(selectedInstance.Id);
            }
        }
    }

    private void RaiseLaunchFailed(string? instanceId, int exitCode)
        => LaunchFailed?.Invoke(this, new LaunchFailedEventArgs(instanceId, exitCode));

    private static int DetermineExitCodeForError(string? error)
    {
        if (string.IsNullOrEmpty(error))
            return ErrorDownloadFailed;

        var normalized = error.ToLowerInvariant();

        if (normalized.Contains("not installed") || normalized.Contains("no game client"))
            return ErrorNotInstalled;

        if (normalized.Contains("mirror") &&
            (normalized.Contains("unreachable") || normalized.Contains("failed")))
            return ErrorMirrorUnreachable;

        if (normalized.Contains("launch"))
            return ErrorLaunchFailed;

        if (normalized.Contains("download"))
            return ErrorDownloadFailed;

        return ErrorDownloadFailed;
    }
}

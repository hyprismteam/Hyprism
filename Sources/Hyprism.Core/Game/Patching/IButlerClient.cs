// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

namespace Hyprism.Core.Game.Patching;

/// <summary>
/// Provides functionality for managing the Butler patching tool,
/// including installation and applying differential patches
/// </summary>
public interface IButlerClient
{
    /// <summary>
    /// Gets the configured executable path or the managed Butler path.
    /// </summary>
    /// <returns>The absolute path to the Butler binary</returns>
    string GetButlerPath();

    /// <summary>
    /// Checks whether Butler is installed on the system
    /// </summary>
    /// <returns><c>true</c> if Butler is installed and accessible; otherwise, <c>false</c></returns>
    bool IsButlerInstalled();

    /// <summary>
    /// Verifies the configured Butler executable when supplied, or installs a managed copy as needed.
    /// </summary>
    /// <param name="progressCallback">Optional callback for reporting progress (percentage, status message)</param>
    /// <param name="cancellationToken">Token used to cancel installation</param>
    /// <returns>The path to the installed Butler executable</returns>
    /// <exception cref="InvalidOperationException">The configured Butler executable could not run successfully.</exception>
    /// <exception cref="OperationCanceledException">Thrown when Butler installation is cancelled</exception>
    Task<string> EnsureButlerInstalledAsync(
        Action<int, string>? progressCallback = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a PWR (patch) file to a target directory using Butler
    /// </summary>
    /// <param name="pwrFile">The path to the PWR patch file</param>
    /// <param name="targetDir">The target directory to apply the patch to</param>
    /// <param name="progressCallback">Optional callback for reporting progress (percentage, status message)</param>
    /// <param name="externalCancellationToken">Token to cancel the operation</param>
    /// <returns>A task that completes after Butler applies the patch</returns>
    /// <exception cref="OperationCanceledException">Thrown when the operation is cancelled</exception>
    /// <exception cref="InvalidOperationException">Thrown when Butler cannot apply the patch</exception>
    Task ApplyPwrAsync(string pwrFile, string targetDir, Action<int, string>? progressCallback = null, CancellationToken externalCancellationToken = default);
}

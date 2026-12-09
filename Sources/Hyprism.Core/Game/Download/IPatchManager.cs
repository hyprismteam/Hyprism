// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

namespace Hyprism.Core.Game.Download;

/// <summary>
/// Manages differential game updates by downloading and applying Butler patches
/// </summary>
public interface IPatchManager
{
    /// <summary>
    /// Applies differential patches from installedVersion to the selected target version.
    /// Downloads and applies patch files sequentially to update the game
    /// </summary>
    /// <param name="versionPath">A private writable game directory prepared for Butler. The directory must contain no shared hard links.</param>
    /// <param name="branch">The game branch ("release" or "pre-release")</param>
    /// <param name="installedVersion">The currently installed version number</param>
    /// <param name="targetVersion">The target version number to update to</param>
    /// <param name="ct">Token to cancel the update operation</param>
    /// <exception cref="OperationCanceledException">Thrown if the operation is cancelled</exception>
    /// <exception cref="InvalidOperationException">Thrown if a patch file is not found or cannot be applied</exception>
    Task ApplyDifferentialUpdateAsync(
        string versionPath,
        string branch,
        int installedVersion,
        int targetVersion,
        CancellationToken ct = default);
}

// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using Hyprism.Core.Infrastructure;

namespace Hyprism.Core.Accounts;

/// <summary>
/// Provides static helpers for persisting and loading <see cref="HytaleAuthSession"/> data
/// to/from profile-scoped or legacy root-level JSON files.
/// </summary>
internal static class TokenStore
{
    private const string SessionFileName = "HytaleSession.json";
    private const string LegacySessionFileName = "hytale_session.json";

    /// <summary>
    /// Resolves the canonical session file path for the current profile.
    /// Falls back to app root when no profile folder is available.
    /// </summary>
    /// <param name="profileFolder">
    /// The resolved path of the active profile folder, or <c>null</c> if no profile is active.
    /// </param>
    /// <param name="appDir">The launcher application data directory.</param>
    /// <returns>Absolute path to the session JSON file.</returns>
    public static string GetSessionFilePath(string? profileFolder, string appDir)
    {
        if (profileFolder != null)
            return LauncherJsonFile.GetPath(profileFolder, SessionFileName, LegacySessionFileName);
        return GetLegacySessionFilePath(appDir);
    }

    /// <summary>
    /// Gets the legacy (pre-profile) session file path at the app root.
    /// </summary>
    /// <returns>The requested legacy session file path</returns>
    public static string GetLegacySessionFilePath(string appDir) =>
        LauncherJsonFile.GetPath(appDir, SessionFileName, LegacySessionFileName);

    /// <summary>
    /// Loads a <see cref="HytaleAuthSession"/> from the specified file path.
    /// Returns <c>null</c> when the file does not exist or deserialisation fails.
    /// </summary>
    /// <returns>The loaded value, or null when unavailable</returns>
    public static HytaleAuthSession? Load(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<HytaleAuthSession>(stream, JsonDefaults.CaseInsensitive);
        }
        catch (Exception ex)
        {
            Logger.Warning("TokenStore", $"Failed to load session from '{filePath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Persists a <see cref="HytaleAuthSession"/> to the specified file path.
    /// </summary>
    /// <returns>True when the replacement session file was saved successfully.</returns>
    public static bool Save(string filePath, HytaleAuthSession session)
    {
        var temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporaryPath, options))
                JsonSerializer.Serialize(stream, session, JsonDefaults.Indented);
            File.Move(temporaryPath, filePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Delete(temporaryPath);
            Logger.Warning("TokenStore", $"Failed to save session to '{filePath}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Deletes the session file at the specified path (best-effort, ignores errors).
    /// </summary>
    public static void Delete(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch (Exception ex)
        {
            Logger.Warning("TokenStore", $"Failed to delete session file '{filePath}': {ex.Message}");
        }
    }
}

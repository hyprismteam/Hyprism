// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.Versioning;
using Hyprism.Core.Infrastructure;

namespace Hyprism.Desktop.Platform;

internal static class InstanceShortcut
{
    private const string FlatpakId = "io.github.hyprismteam.Hyprism";
    internal static string Extension => OperatingSystem.IsWindows() ? ".lnk" :
        OperatingSystem.IsMacOS() ? ".command" : ".desktop";

    public static async Task SaveAsync(IFilePicker picker, string name, string instanceId, string label)
    {
        if (!DesktopRequest.IsValidId(instanceId))
            throw new ArgumentException(nameof(instanceId));

        var title = LauncherUtilities.SanitizeFileName(name.ReplaceLineEndings(" "));
        var path = await picker.SaveFileAsync(title + Extension, $"{label}|*{Extension}",
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        if (string.IsNullOrEmpty(path))
            return;

        if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            path += Extension;
            if (File.Exists(path))
                throw new IOException($"File already exists: {path}");
        }

        var command = GetLauncherCommand();
        if (OperatingSystem.IsWindows())
        {
            SaveWindowsShortcut(path, command, instanceId);
            return;
        }

        var content = OperatingSystem.IsMacOS()
            ? BuildMacCommand(command, instanceId)
            : BuildDesktopEntry(command, title, instanceId);
        await File.WriteAllTextAsync(path, content);
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
    }

    private static string[] GetLauncherCommand()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing launcher path.");
        if (OperatingSystem.IsWindows() && Path.GetFileName(executable).Equals("hyprism.exe", StringComparison.OrdinalIgnoreCase))
        {
            var windowed = Path.Combine(AppContext.BaseDirectory, "Hyprism Launcher.exe");
            if (File.Exists(windowed))
                return [windowed];
        }

        if (OperatingSystem.IsLinux())
        {
            if (Environment.GetEnvironmentVariable("FLATPAK_ID") == FlatpakId)
                return ["flatpak", "run", FlatpakId];
            if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage)
                return [appImage];

            // The Linux installer updates this symlink when it installs a new version.
            var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "bin", "hyprism");
            if (File.Exists(link) && File.ResolveLinkTarget(link, true)?.FullName == executable)
                return [link];
        }

        return Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? [executable, typeof(Program).Assembly.Location]
            : [executable];
    }

    [SupportedOSPlatform("windows")]
    private static void SaveWindowsShortcut(string path, string[] command, string instanceId)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = command[0];
        link.Arguments = command.Length == 1
            ? $"--launch {instanceId}"
            : $"\"{command[1]}\" --launch {instanceId}";
        link.Save();
    }

    internal static string BuildMacCommand(string[] command, string instanceId)
    {
        var launcher = string.Join(" ", command.Select(arg => "'" + arg.Replace("'", "'\\''") + "'"));
        return $"#!/bin/sh\nexec {launcher} --launch {instanceId}\n";
    }

    internal static string BuildDesktopEntry(string[] command, string name, string instanceId)
    {
        // Desktop entries unescape string values before parsing the quoted Exec arguments.
        static string Quote(string arg) => "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("$", "\\$").Replace("`", "\\`").Replace("\\", "\\\\")
            .Replace("%", "%%").ReplaceLineEndings("\\n") + "\"";

        var launcher = string.Join(" ", command.Select(Quote));
        // GLib checks the executable path before expanding a literal %% in Exec.
        if (command[0].Contains('%'))
            launcher = "env " + launcher;
        return $"""
            [Desktop Entry]
            Type=Application
            Name={name.Replace("\\", "\\\\")}
            Exec={launcher} --launch {instanceId}
            Icon={FlatpakId}
            Terminal=false

            """;
    }
}

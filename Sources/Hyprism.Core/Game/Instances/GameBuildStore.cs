// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hyprism.Core.Infrastructure;

namespace Hyprism.Core.Game.Instances;

internal sealed class GameBuildStore(string instanceRoot)
{
    internal const string InstallDirectory = ".installing-game";
    private const string InstallPlanFile = "Install.json";
    private static readonly HashSet<string> InstanceEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "UserData", "Meta.json", "metadata.json", "HyprismExport.json", "logo.png", "icon.png",
        "launch.sh", "staging-temp", InstallDirectory
    };

    private readonly string _root = Path.Combine(instanceRoot, ".versions");

    /// <returns>The shared lock path for installation and build cleanup.</returns>
    public static string GetLockPath(string appDirectory) => Path.Combine(appDirectory, "Runtime", "GameInstall.lock");

    /// <returns>The path of the extracted build in the local platform's store.</returns>
    public string GetBuildPath(string branch, int build) =>
        Path.Combine(GetBranchPath(branch), build.ToString(CultureInfo.InvariantCulture));

    private string GetBranchPath(string branch)
    {
        branch = LauncherUtilities.NormalizeVersionType(branch).ToLowerInvariant();
        var directory = branch is "release" or "pre-release"
            ? branch
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(branch)));
        return Path.Combine(_root, $"{LauncherUtilities.GetOS()}-{LauncherUtilities.GetArch()}", directory);
    }

    /// <returns>A new private workspace for download extraction or patching.</returns>
    public string CreateWorkspace()
    {
        var staging = Path.Combine(_root, ".staging");
        DeleteDirectory(staging);
        return Directory.CreateDirectory(Path.Combine(staging, Guid.NewGuid().ToString("N"))).FullName;
    }

    public void RemoveUnusedBuild(string branch, int build, IInstanceRepository instances)
    {
        if (build <= 0)
            return;

        var buildPath = GetBuildPath(branch, build);
        if (!Directory.Exists(buildPath))
            return;

        foreach (var instance in instances.GetCachedInstances())
        {
            if (!string.Equals(LauncherUtilities.NormalizeVersionType(instance.Branch),
                    LauncherUtilities.NormalizeVersionType(branch), StringComparison.OrdinalIgnoreCase))
                continue;

            var path = instances.GetInstancePathById(instance.Id);
            if (path is not null && instances.GetInstanceMeta(path)?.InstalledVersion == build)
                return;
        }

        DeleteDirectory(buildPath);
    }

    public void Publish(string workPath, string branch, int build, CancellationToken ct)
    {
        var branchPath = GetBranchPath(branch);
        Directory.CreateDirectory(branchPath);
        var nearbyBuild = Directory.EnumerateDirectories(branchPath)
            .Select(path => (Path: path, Build: int.TryParse(Path.GetFileName(path), out var number) ? number : 0))
            .Where(other => other.Build > 0 && other.Build != build)
            .OrderBy(other => Math.Abs((long)other.Build - build))
            .Select(other => other.Path)
            .FirstOrDefault();
        if (nearbyBuild is not null)
            ShareUnchangedFiles(nearbyBuild, workPath, ct);

        ct.ThrowIfCancellationRequested();
        Directory.Move(workPath, GetBuildPath(branch, build));
    }

    public static void CopyPatchBase(string source, string destination, CancellationToken ct) =>
        CopyPayload(source, destination, allowHardLinks: false, ct);

    /// <returns>True when the staged instance shares data blocks or file links with the source.</returns>
    public static bool StageInstallation(
        string source, string instancePath, string branch, int build, bool allowHardLinks, CancellationToken ct)
    {
        var workPath = Path.Combine(instancePath, InstallDirectory);
        var staged = Path.Combine(workPath, "New");
        var shared = CopyPayload(source, staged, allowHardLinks, ct);

        // The legacy mods manifest belongs to the instance even though it lives under Client.
        var legacyMods = new DirectoryInfo(Path.Combine(instancePath, "Client", "mods"));
        if (legacyMods.Exists && legacyMods.LinkTarget is null && Directory.Exists(Path.Combine(staged, "Client")))
        {
            CopyTree(legacyMods, Path.Combine(staged, "Client", "mods"), Path.Combine("Client", "mods"),
                allowHardLinks: false, ct);
        }

        ct.ThrowIfCancellationRequested();
        var entries = new DirectoryInfo(staged).EnumerateFileSystemInfos().Select(entry => entry.Name)
            .OrderBy(name => string.Equals(name, "Client", StringComparison.OrdinalIgnoreCase)).ToArray();
        var planPath = Path.Combine(workPath, InstallPlanFile);
        File.WriteAllText(planPath + ".tmp", JsonSerializer.Serialize(new InstallPlan(branch, build, entries)));
        File.Move(planPath + ".tmp", planPath);
        return shared;
    }

    /// <returns>True when a staged installation must finish before the next launch.</returns>
    public static bool HasPendingPlacement(string instancePath) =>
        File.Exists(Path.Combine(instancePath, InstallDirectory, InstallPlanFile));

    /// <returns>True when an existing installation plan has placed the selected build.</returns>
    public static bool ResumePlacement(string instancePath, string branch, int build)
    {
        var workPath = Path.Combine(instancePath, InstallDirectory);
        var planPath = Path.Combine(workPath, InstallPlanFile);
        if (!File.Exists(planPath))
        {
            DeleteDirectory(workPath);
            return false;
        }

        var plan = JsonSerializer.Deserialize<InstallPlan>(File.ReadAllText(planPath))
            ?? throw new InvalidDataException("Invalid pending game installation");
        if (plan.Entries.Any(name => string.IsNullOrEmpty(name) || name is "." or ".." ||
            !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) || InstanceEntries.Contains(name)))
        {
            throw new InvalidDataException("Invalid pending game installation paths");
        }

        var previousDirectory = Path.Combine(workPath, "Previous");
        Directory.CreateDirectory(previousDirectory);
        var install = branch == plan.Branch && build == plan.Build;
        foreach (var name in plan.Entries)
        {
            var staged = Path.Combine(workPath, "New", name);
            var previous = Path.Combine(previousDirectory, name);
            var destination = Path.Combine(instancePath, name);
            if (install)
            {
                if (!Path.Exists(staged))
                    continue;
                if (Path.Exists(destination))
                    MoveEntry(destination, previous);
                MoveEntry(staged, destination);
            }
            else
            {
                if (!Path.Exists(staged) && Path.Exists(destination))
                    MoveEntry(destination, staged);
                if (Path.Exists(previous))
                    MoveEntry(previous, destination);
            }
        }

        if (!install)
            DeleteDirectory(workPath);
        return install;
    }

    public static void CompletePlacement(string instancePath) => DeleteDirectory(Path.Combine(instancePath, InstallDirectory));

    public static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warning("Download", $"Could not clean game installation directory '{path}': {ex.Message}");
        }
    }

    private static void MoveEntry(string source, string destination)
    {
        if (Directory.Exists(source))
            Directory.Move(source, destination);
        else
            File.Move(source, destination);
    }

    private static bool CopyPayload(string source, string destination, bool allowHardLinks, CancellationToken ct) =>
        CopyTree(new DirectoryInfo(source), destination, "", allowHardLinks, ct);

    private static bool CopyTree(DirectoryInfo source, string destination, string relativePath,
        bool allowHardLinks, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        var shared = false;
        foreach (var entry in source.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (relativePath.Length == 0 && InstanceEntries.Contains(entry.Name))
                continue;
            var relativeEntry = Path.Combine(relativePath, entry.Name);
            if (relativeEntry.Equals(Path.Combine("Client", "mods"), StringComparison.OrdinalIgnoreCase))
                continue;

            var target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo directory)
            {
                if (directory.LinkTarget is { } link)
                    Directory.CreateSymbolicLink(target, link);
                else
                    shared |= CopyTree(directory, target, relativeEntry, allowHardLinks, ct);
            }
            else
            {
                // Deep signing on macOS can write more than the main executable.
                var link = allowHardLinks && IsStaticFile(relativeEntry) &&
                    !(OperatingSystem.IsMacOS() && IsInside(relativeEntry, Path.Combine("Client", "Hytale.app")));
                shared |= GameFileCopy.Copy((FileInfo)entry, target, link, ct);
            }
        }

        return shared;
    }

    private static bool IsStaticFile(string relativePath)
    {
        if (relativePath.Equals("Assets.zip", StringComparison.OrdinalIgnoreCase))
            return true;

        var name = Path.GetFileName(relativePath);
        return (IsInside(relativePath, "Client") || IsInside(relativePath, "Server")) &&
            !IsInside(relativePath, Path.Combine("Client", "mods")) &&
            !name.StartsWith('.') &&
            !name.Equals("HytaleClient", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("HytaleClient.exe", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("HytaleServer.jar", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".patched_custom", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".original", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".aot", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".jsa", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInside(string path, string directory) =>
        path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void ShareUnchangedFiles(string previous, string current, CancellationToken ct)
    {
        const int bufferSize = 128 * 1024;
        var left = ArrayPool<byte>.Shared.Rent(bufferSize);
        var right = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var originals = new DirectoryInfo(previous).EnumerateFiles("*", options)
                .ToDictionary(file => Path.GetRelativePath(previous, file.FullName), StringComparer.Ordinal);
            var files = new DirectoryInfo(current).EnumerateFiles("*", options);
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(current, file.FullName);
                if (!IsStaticFile(relative) || !originals.TryGetValue(relative, out var other) ||
                    file.Length != other.Length ||
                    file.Attributes != other.Attributes ||
                    (!OperatingSystem.IsWindows() && file.UnixFileMode != other.UnixFileMode) ||
                    !ContentsEqual(other, file, left, right, bufferSize, ct))
                {
                    continue;
                }

                var temporary = file.FullName + ".share-" + Guid.NewGuid().ToString("N");
                try
                {
                    if (GameFileCopy.TryShare(other, temporary))
                        File.Move(temporary, file.FullName, overwrite: true);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(left);
            ArrayPool<byte>.Shared.Return(right);
        }
    }

    private static bool ContentsEqual(FileInfo first, FileInfo second, byte[] left, byte[] right, int bufferSize,
        CancellationToken ct)
    {
        using var a = first.OpenRead();
        using var b = second.OpenRead();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var size = a.ReadAtLeast(left.AsSpan(0, bufferSize), bufferSize, false);
            b.ReadExactly(right.AsSpan(0, size));
            if (!left.AsSpan(0, size).SequenceEqual(right.AsSpan(0, size)))
                return false;
            if (size < bufferSize)
                return b.ReadByte() == -1;
        }
    }

    private sealed record InstallPlan(string Branch, int Build, string[] Entries);
}

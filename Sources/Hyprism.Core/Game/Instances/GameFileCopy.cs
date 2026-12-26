// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Hyprism.Core.Game.Instances;

internal static class GameFileCopy
{
    // Linux FICLONE takes the source file descriptor as its argument.
    private const uint CloneExtents = 0x40049409;

    /// <returns>True when the destination shares blocks or a file link with the source.</returns>
    public static bool Copy(FileInfo source, string destination, bool allowHardLink, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (source.LinkTarget is { } target)
        {
            File.CreateSymbolicLink(destination, target);
            return false;
        }

        if (TryClone(source, destination))
            return true;

        if (allowHardLink && TryHardLink(source, destination))
            return true;

        source.CopyTo(destination);
        return false;
    }

    /// <returns>True when the destination was cloned or linked.</returns>
    public static bool TryShare(FileInfo source, string destination) =>
        TryClone(source, destination) || TryHardLink(source, destination);

    private static bool TryClone(FileInfo source, string destination)
    {
        if (OperatingSystem.IsMacOS())
            return CloneFile(source.FullName, destination, 0) == 0;

        if (!OperatingSystem.IsLinux())
            return false;

        using var input = File.OpenHandle(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var output = File.OpenHandle(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (IoControl(output, CloneExtents, input.DangerousGetHandle().ToInt32()) == 0)
            {
                File.SetUnixFileMode(output, File.GetUnixFileMode(input));
                File.SetLastWriteTimeUtc(output, source.LastWriteTimeUtc);
                return true;
            }
        }

        File.Delete(destination);
        return false;
    }

    private static bool TryHardLink(FileInfo source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            // Read-only NTFS files cannot be removed by ordinary instance cleanup.
            return !source.IsReadOnly && CreateHardLink(destination, source.FullName, IntPtr.Zero);
        }

        return Link(source.FullName, destination) == 0;
    }

    [DllImport("libc", EntryPoint = "ioctl")]
    private static extern int IoControl(SafeFileHandle fd, nuint request, int sourceFd);

    [DllImport("libc", EntryPoint = "clonefile")]
    private static extern int CloneFile([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, int flags);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string destination, string source, IntPtr securityAttributes);
}

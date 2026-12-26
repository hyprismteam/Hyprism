// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;

namespace Hyprism.Core.Infrastructure;

internal static class ExclusiveFileLock
{
    /// <returns>The held lock, or null when another operation holds it.</returns>
    public static FileStream? TryAcquire(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (IsSharingViolation(exception))
        {
            return null;
        }
    }

    /// <returns>The held lock, released when the caller disposes the stream.</returns>
    public static async Task<FileStream> AcquireAsync(
        string path, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var started = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                if (timeout != Timeout.InfiniteTimeSpan && started.Elapsed >= timeout)
                    throw new TimeoutException($"Timed out acquiring the file lock at '{path}'", exception);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsSharingViolation(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult == unchecked((int)0x80070020)
        // FileStream reports the native EWOULDBLOCK value on Unix.
        : exception.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);
}

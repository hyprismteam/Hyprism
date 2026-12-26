// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core.Game.Patching;

namespace Hyprism.Core.Tests.Game.Patching;

public sealed class ButlerClientTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnsureButlerInstalledAsync_VerifiesTheConfiguredExecutable(bool works)
    {
        if (OperatingSystem.IsWindows())
            return;

        const string variable = "HYPRISM_BUTLER_PATH";
        var previousValue = Environment.GetEnvironmentVariable(variable);
        var root = Directory.CreateTempSubdirectory("hyprism-butler-");

        try
        {
            var executable = Path.Combine(root.FullName, "packaged butler");
            File.WriteAllText(executable, works ? "#!/bin/sh\n[ \"$1\" = version ]\n" : "#!/bin/sh\nexit 1\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(variable, executable);
            var client = new ButlerClient(Path.Combine(root.FullName, "app"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            if (works)
            {
                Assert.Equal(executable, await client.EnsureButlerInstalledAsync(cancellationToken: timeout.Token));
            }
            else
            {
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.EnsureButlerInstalledAsync(cancellationToken: timeout.Token));
                Assert.Contains(variable, exception.Message);
                Assert.True(File.Exists(executable));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousValue);
            root.Delete(recursive: true);
        }
    }
}

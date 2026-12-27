// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hyprism.Desktop.Platform;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class DesktopCommandLineTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("hyprism-cli-");

    [Fact]
    public async Task InformationCommandsExitWithoutActivatingTheWindowOrWritingLauncherData()
    {
        using var running = new DesktopRequests(_data.FullName);

        var help = await RunAsync("--help");
        Assert.Contains("--help", help);
        Assert.Contains("--version", help);
        Assert.Contains("--list-instances", help);
        Assert.Contains("--list-profiles", help);
        Assert.Contains("--current-profile", help);
        Assert.Contains("--profile <ID>", help);
        Assert.Contains("--launch <ID>", help);
        Assert.Contains(DesktopApplicationInfo.Version, await RunAsync("--version"));
        Assert.NotEmpty(await RunAsync("--list-instances"));
        Assert.NotEmpty(await RunAsync("--list-profiles"));
        Assert.NotEmpty(await RunAsync("--current-profile"));

        Assert.False(running.Reader.TryRead(out _));
        Assert.Empty(_data.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task CommandsUseTheConfiguredLanguageForHelpVersionNamesAndErrors()
    {
        File.WriteAllText(Path.Combine(_data.FullName, "Config.json"), """{"Language":"ru-RU"}""");
        var help = await RunAsync("--help");
        Assert.Contains("Показать эту справку.", help);
        Assert.Contains("--launch=<ID>", help);
        Assert.Contains("--profile=<ID>", help);
        Assert.Contains("Показать ID и никнейм активного профиля.", help);
        Assert.Equal($"Версия Hyprism {DesktopApplicationInfo.Version}", await RunAsync("--version"));
        Assert.Equal("Экземпляры не найдены.", await RunAsync("--list-instances"));
        Assert.Equal("Нет сохранённых профилей", await RunAsync("--list-profiles"));
        Assert.Equal("Активный профиль не выбран.", await RunAsync("--current-profile"));
        Assert.Contains("Использование", await RunAsync("--launch", expectedExitCode: 2));

        var id = Guid.NewGuid().ToString();
        var folder = _data.CreateSubdirectory(Path.Combine("Instances", id));
        File.WriteAllText(Path.Combine(folder.FullName, "Meta.json"),
            JsonSerializer.Serialize(new { Id = id, Name = "My World", Version = 42 }));
        var list = await RunAsync("--list-instances");
        Assert.Contains("Имя экземпляра", list);
        Assert.Contains($"{id}  My World", list);
    }

    [Fact]
    public async Task ProfileCommandsShowSavedIdsInOrderAndForwardOnlyKnownProfiles()
    {
        using var running = new DesktopRequests(_data.FullName);
        var first = Guid.NewGuid().ToString();
        var second = Guid.NewGuid().ToString();
        var uuid = Guid.NewGuid().ToString();
        File.WriteAllText(Path.Combine(_data.FullName, "config.json"),
            JsonSerializer.Serialize(new { language = "ru-RU", selectedProfileId = second }));
        var folder = _data.CreateSubdirectory("Profiles");
        var path = Path.Combine(folder.FullName, "profiles.json");
        var json = JsonSerializer.Serialize(new object[]
        {
            new { id = first, name = "Player", uuid },
            new { id = second, name = "Player", uuid = Guid.NewGuid(), isOfficial = true },
            new { name = "NoId", uuid },
            new { id = "broken", name = "NoUUID" }
        });
        File.WriteAllText(path, json);

        var lines = (await RunAsync("--list-profiles")).Split(Environment.NewLine);
        Assert.Equal(3, lines.Length);
        Assert.EndsWith("Никнейм", lines[0]);
        Assert.Equal($"{first}  Player", lines[1]);
        Assert.Equal($"{second}  Player  (Активен)", lines[2]);
        Assert.Equal($"{lines[0]}{Environment.NewLine}{second}  Player", await RunAsync("--current-profile"));
        Assert.Contains("не найден", await RunAsync($"--profile={uuid}", expectedExitCode: 1));
        Assert.False(running.Reader.TryRead(out _));

        Assert.Empty(await RunAsync($"--profile={first}"));
        Assert.True(running.Reader.TryRead(out var request));
        Assert.Equal(new DesktopRequest(ProfileId: first), request);
        Assert.Contains(folder.EnumerateFiles(), file => file.Name == "profiles.json");
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public async Task UnreadableProfilesReportLocalizedErrorsAndNeverStartTheLauncher()
    {
        File.WriteAllText(Path.Combine(_data.FullName, "Config.json"), """{"Language":"ru-RU"}""");
        var path = Path.Combine(_data.CreateSubdirectory("Profiles").FullName, "Profiles.json");
        File.WriteAllText(path, "{");

        foreach (var argument in new[] { "--list-profiles", "--current-profile", "--profile=unknown" })
            Assert.Contains("Не удалось прочитать Profiles.json", await RunAsync(argument, expectedExitCode: 1));
        Assert.Equal("{", File.ReadAllText(path));
    }

    [Fact]
    public async Task ListReadsCurrentMetadataAndKeepsDuplicateNamesDistinct()
    {
        const string first = "11111111-1111-4111-8111-111111111111";
        const string second = "22222222-2222-4222-8222-222222222222";
        File.WriteAllText(Path.Combine(_data.FullName, "config.json"),
            """{"language":"en-US","instanceDirectory":"Games"}""");
        var root = _data.CreateSubdirectory("Games");
        foreach (var id in new[] { second, first })
        {
            var folder = root.CreateSubdirectory(id);
            File.WriteAllText(Path.Combine(folder.FullName, "meta.json"),
                JsonSerializer.Serialize(new { Id = id, Name = "Мой мир", Version = 42 }));
        }

        var legacy = root.CreateSubdirectory(Path.Combine("release", "older"));
        File.WriteAllText(Path.Combine(legacy.FullName, "Meta.json"),
            """{"Id":"legacy","Name":"Hytale","Version":42,"VersionName":"2.1"}""");
        var broken = root.CreateSubdirectory(Guid.NewGuid().ToString());
        File.WriteAllText(Path.Combine(broken.FullName, "Meta.json"), "{");

        var lines = (await RunAsync("--list-instances")).Split(Environment.NewLine);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("ID", lines[0]);
        Assert.EndsWith("Instance Name", lines[0]);
        Assert.StartsWith("legacy", lines[1]);
        Assert.EndsWith("Hytale 2.1", lines[1]);
        Assert.Equal($"{first}  Мой мир", lines[2]);
        Assert.Equal($"{second}  Мой мир", lines[3]);
        Assert.False(File.Exists(Path.Combine(root.FullName, "Instances.json")));
        Assert.Contains(_data.EnumerateFiles(), file => file.Name == "config.json");
        Assert.Contains(root.GetDirectories(first).Single().EnumerateFiles(), file => file.Name == "meta.json");
    }

    [Fact]
    public async Task InvalidInputReportsErrorsWithoutRepairingTheConfig()
    {
        var path = Path.Combine(_data.FullName, "Config.json");
        File.WriteAllText(path, "{");

        Assert.Contains("Config.json", await RunAsync("--list-instances", expectedExitCode: 1));
        Assert.Contains("Config.json", await RunAsync("--current-profile", expectedExitCode: 1));
        Assert.Contains("Config.json", await RunAsync("--profile=one", expectedExitCode: 1));
        Assert.Contains("--help", await RunAsync("--list-instances=extra", expectedExitCode: 2));
        Assert.Contains(DesktopApplicationInfo.Version, await RunAsync("--version"));
        Assert.Equal("{", File.ReadAllText(path));
    }

    private async Task<string> RunAsync(string argument, int expectedExitCode = 0)
    {
        var executable = OperatingSystem.IsWindows() ? "Hyprism.Desktop.exe" : "Hyprism.Desktop";
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, executable))
        {
            ArgumentList = { argument },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        start.Environment["HYPRISM_DATA"] = _data.FullName;
        start.Environment["HOME"] = _data.FullName;
        start.Environment["XDG_DATA_HOME"] = _data.FullName;
        start.Environment["LANG"] = "en_US.UTF-8";
        start.Environment["LC_ALL"] = "en_US.UTF-8";
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(expectedExitCode, process.ExitCode);
            Assert.Empty(expectedExitCode == 0 ? await stderr : await stdout);
            return (expectedExitCode == 0 ? await stdout : await stderr).TrimEnd();
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    public void Dispose() => _data.Delete(recursive: true);
}

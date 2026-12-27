// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Hyprism.Core.Accounts;
using Hyprism.Core.Game.Instances;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Models;
using Hyprism.Desktop.Localization;
using Hyprism.Desktop.Screens.Instances;

namespace Hyprism.Desktop.Platform;

internal enum DesktopCommand
{
    Open,
    Launch,
    Help,
    Version,
    ListInstances,
    ListProfiles,
    CurrentProfile,
    Invalid
}

internal static class DesktopCommandLine
{
    public static DesktopCommand Parse(string[] args, out DesktopRequest request)
    {
        request = default;
        if (!args.Any(arg => arg.StartsWith("--", StringComparison.Ordinal)))
            return DesktopCommand.Open;
        if (args is ["--help"]) return DesktopCommand.Help;
        if (args is ["--version"]) return DesktopCommand.Version;
        if (args is ["--list-instances"]) return DesktopCommand.ListInstances;
        if (args is ["--list-profiles"]) return DesktopCommand.ListProfiles;
        if (args is ["--current-profile"]) return DesktopCommand.CurrentProfile;

        string? instanceId = null, profileId = null;
        for (var i = 0; i < args.Length; i++)
        {
            var parts = args[i].Split('=', 2);
            if (parts.Length == 1 && ++i == args.Length)
                return DesktopCommand.Invalid;
            var id = parts.Length == 2 ? parts[1] : args[i];
            if (!DesktopRequest.IsValidId(id))
                return DesktopCommand.Invalid;

            if (parts[0] == "--launch" && instanceId is null)
                instanceId = id;
            else if (parts[0] == "--profile" && profileId is null)
                profileId = id;
            else
                return DesktopCommand.Invalid;
        }

        request = new DesktopRequest(instanceId, profileId);
        return instanceId is null ? DesktopCommand.Open : DesktopCommand.Launch;
    }

    public static int Run(DesktopCommand command)
    {
        var appDir = LauncherUtilities.GetEffectiveAppDir();
        var text = PrepareOutput(appDir, out var config, out var configError);
        switch (command)
        {
            case DesktopCommand.Help:
                WriteHelp(Console.Out, text);
                return 0;
            case DesktopCommand.Version:
                Console.WriteLine(text.Format("cli.versionOutput", DesktopApplicationInfo.Version));
                return 0;
            case DesktopCommand.ListInstances:
            case DesktopCommand.ListProfiles:
            case DesktopCommand.CurrentProfile:
                if (configError)
                {
                    Console.Error.WriteLine(text["cli.configError"]);
                    return 1;
                }

                try
                {
                    if (command == DesktopCommand.ListInstances)
                        ListInstances(text, appDir, config?.InstanceDirectory);
                    else
                        ListProfiles(text, appDir, config?.SelectedProfileId, command == DesktopCommand.CurrentProfile);
                    return 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
                {
                    Console.Error.WriteLine(text[command == DesktopCommand.ListInstances ? "cli.listError" : "cli.profilesError"]);
                    return 1;
                }
            default:
                WriteHelp(Console.Error, text);
                return 2;
        }
    }

    public static bool CheckProfile(string appDir, string profileId)
    {
        var readError = "cli.configError";
        try
        {
            // A normal startup can replace unreadable settings. Leave them intact on a failed switch.
            _ = JsonConfigStore.ReadExisting(appDir);
            readError = "cli.profilesError";
            if (JsonProfileRepository.ReadProfileList(appDir)
                .Any(profile => string.Equals(profile.Id, profileId, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ReportError(readError);
            return false;
        }

        ReportError("cli.profileNotFound", profileId, "--list-profiles");
        return false;
    }

    public static void ReportError(string key, params object[] args)
    {
        var text = PrepareOutput(LauncherUtilities.GetEffectiveAppDir(), out _, out _);
        Console.Error.WriteLine(text.Format(key, args));
    }

    private static StringLocalizer PrepareOutput(string appDir, out Config? config, out bool configError)
    {
        if (OperatingSystem.IsWindows())
        {
            // Write directly to the Windows console without changing the parent shell's code page.
            AttachConsole(uint.MaxValue);
            Console.OutputEncoding = Encoding.Unicode;
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            if (Console.IsErrorRedirected)
                Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }

        try
        {
            config = JsonConfigStore.ReadExisting(appDir);
            configError = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            config = null;
            configError = true;
        }

        return new StringLocalizer(string.IsNullOrWhiteSpace(config?.Language)
            ? CultureInfo.CurrentUICulture.Name
            : config.Language);
    }

    private static void WriteHelp(TextWriter output, StringLocalizer text)
    {
        output.WriteLine($"""
            {text.Format("cli.usage", "hyprism")}

            {text["cli.open"]}

              --help               {text["cli.help"]}
              --version            {text["cli.version"]}
              --list-instances     {text["cli.listInstances"]}
              --list-profiles      {text["cli.listProfiles"]}
              --current-profile    {text["cli.currentProfile"]}
              --launch <ID>        {text["cli.launch"]}
              --profile <ID>       {text.Format("cli.profile", "--launch")}
              --launch=<ID>        {text.Format("cli.alias", "--launch <ID>")}
              --profile=<ID>       {text.Format("cli.alias", "--profile <ID>")}
            """);
    }

    private static void ListInstances(StringLocalizer text, string appDir, string? instanceDirectory)
    {
        var instances = InstanceRepository.ReadInstanceList(appDir, instanceDirectory)
            .Where(item => DesktopRequest.IsValidId(item.Id))
            .Select(item => (item.Id, Name: InstancesViewModel.FormatInstanceName(item, text)))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        WriteList(instances, text["instances.instanceName"], text["cli.noInstances"]);
    }

    private static void ListProfiles(StringLocalizer text, string appDir, string? selectedId, bool currentOnly)
    {
        var profiles = JsonProfileRepository.ReadProfileList(appDir)
            .Where(item => DesktopRequest.IsValidId(item.Id) && (!currentOnly || item.Id == selectedId))
            .Select(item => (item.Id, !currentOnly && item.Id == selectedId
                ? $"{item.Name}  ({text["profiles.active"]})" : item.Name))
            .ToArray();
        WriteList(profiles, text["profileEditor.username"], text[currentOnly ? "cli.noCurrentProfile" : "profiles.noProfiles"]);
    }

    private static void WriteList((string Id, string Name)[] rows, string header, string emptyMessage)
    {
        if (rows.Length == 0)
        {
            Console.WriteLine(emptyMessage);
            return;
        }

        var width = Math.Max(2, rows.Max(item => item.Id.Length));
        Console.WriteLine("ID".PadRight(width) + "  " + header);
        foreach (var (id, name) in rows)
        {
            var title = string.Concat((name ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c));
            Console.WriteLine($"{id.PadRight(width)}  {title}");
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);
}

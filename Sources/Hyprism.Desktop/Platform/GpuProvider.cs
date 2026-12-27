// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Text.RegularExpressions;
using Hyprism.Core.Application.Ports;
using Hyprism.Core.Game.Launch;
using Hyprism.Core.Infrastructure;

namespace Hyprism.Desktop.Platform;

/// <summary>
/// Detects graphics adapters through the platform tools available to Desktop
/// </summary>
public sealed class GpuProvider : IGpuProvider
{
    private List<GpuAdapterInfo>? _cachedAdapters;

    /// <inheritdoc/>
    public List<GpuAdapterInfo> GetAdapters()
    {
        if (_cachedAdapters is not null)
            return _cachedAdapters;

        try
        {
            _cachedAdapters = OperatingSystem.IsWindows()
                ? DetectWindows()
                : OperatingSystem.IsLinux()
                    ? DetectLinux("/sys/class/drm", RunProcess("lspci", "-Dnn"))
                    : OperatingSystem.IsMacOS()
                        ? DetectMacOS()
                        : [];
        }
        catch (Exception ex)
        {
            Logger.Warning("GPU", $"GPU detection failed: {ex.Message}");
            _cachedAdapters = [];
        }

        foreach (var adapter in _cachedAdapters)
            Logger.Info("GPU", $"Detected: {adapter.Name} (type={adapter.Type})");

        return _cachedAdapters;
    }

    /// <inheritdoc/>
    public bool HasSingleGpu() => GetAdapters().Count <= 1;

    private static List<GpuAdapterInfo> DetectWindows()
    {
        var output = RunProcess(
            "powershell",
            "-NoProfile -NonInteractive -Command \"Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name + '|||' + $_.AdapterCompatibility }\"");

        if (string.IsNullOrWhiteSpace(output))
            output = RunProcess("wmic", "path win32_videocontroller get name /format:list");

        return output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseWindowsAdapter)
            .Where(adapter => adapter is not null)
            .Select(adapter => adapter!)
            .GroupBy(adapter => adapter.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private static GpuAdapterInfo? ParseWindowsAdapter(string line)
    {
        var parts = line.Split("|||", StringSplitOptions.TrimEntries);
        var name = parts[0].StartsWith("Name=", StringComparison.OrdinalIgnoreCase)
            ? parts[0]["Name=".Length..].Trim()
            : parts[0].Trim();

        if (string.IsNullOrWhiteSpace(name))
            return null;

        return CreateAdapter(name, parts.Length > 1 ? parts[1] : string.Empty);
    }

    internal static List<GpuAdapterInfo> DetectLinux(string drmRoot, string lspciOutput)
    {
        // Keep the DRM devices and their order. Use lspci names only for the same PCI function.
        var named = ParseLinuxLspci(lspciOutput);
        var adapters = DetectLinuxSysfs(drmRoot);
        foreach (var adapter in adapters)
        {
            var match = named.FirstOrDefault(candidate => candidate.PciId == adapter.PciId);
            if (match is null)
                continue;

            adapter.Name = match.Name;
            adapter.Type = match.Type;
        }

        return adapters.Count == 0 ? named : adapters;
    }

    private static List<GpuAdapterInfo> ParseLinuxLspci(string output)
    {
        // The numeric VGA, 3D and display classes work even with a missing or localized PCI database.
        const string pattern = @"^(?<slot>[0-9a-f:.]+) [^\r\n]+ \[03(?:00|02|80)\]: " +
                               @"(?<name>.+) \[(?<vendor>[0-9a-f]{4}):(?<device>[0-9a-f]{4})\]";
        var adapters = new List<GpuAdapterInfo>();
        foreach (Match match in Regex.Matches(output, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            var pciId = GpuLaunchPreference.NormalizePciId(match.Groups["slot"].Value);
            if (pciId.Length == 0)
                continue;

            var adapter = CreateLinuxAdapter(pciId, "0x" + match.Groups["vendor"].Value,
                "0x" + match.Groups["device"].Value, match.Groups["name"].Value);
            if (adapter is not null)
                adapters.Add(adapter);
        }

        return adapters;
    }

    private static List<GpuAdapterInfo> DetectLinuxSysfs(string drmRoot)
    {
        var adapters = new List<GpuAdapterInfo>();

        try
        {
            foreach (var cardPath in Directory.EnumerateDirectories(drmRoot))
            {
                var cardName = Path.GetFileName(cardPath);
                if (!Regex.IsMatch(cardName, @"^card\d+$", RegexOptions.IgnoreCase))
                    continue;

                var devicePath = Path.Combine(cardPath, "device");
                var vendorId = ReadSysfsValue(Path.Combine(devicePath, "vendor"));
                var deviceId = ReadSysfsValue(Path.Combine(devicePath, "device"));
                var adapter = CreateLinuxAdapter(ReadSysfsPciId(devicePath), vendorId, deviceId);
                if (adapter is not null)
                    adapters.Add(adapter);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warning("GPU", $"Linux sysfs adapter detection is unavailable: {ex.Message}");
        }

        return adapters;
    }

    private static string ReadSysfsValue(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string ReadSysfsPciId(string devicePath)
    {
        try
        {
            // Ancestor directories can be PCI bridges. Only the device itself identifies the GPU.
            var uevent = ReadSysfsValue(Path.Combine(devicePath, "uevent"));
            var slot = Regex.Match(uevent, @"(?m)^PCI_SLOT_NAME=([^\r\n]+)");
            return GpuLaunchPreference.NormalizePciId(slot.Success
                ? slot.Groups[1].Value
                : Directory.ResolveLinkTarget(devicePath, returnFinalTarget: true)?.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string GetPciVendorName(string vendorId)
        => vendorId.ToLowerInvariant() switch
        {
            "0x10de" => "NVIDIA",
            "0x1002" or "0x1022" => "AMD",
            "0x8086" => "Intel",
            "0x106b" => "Apple",
            _ => string.Empty
        };

    private static GpuAdapterInfo? CreateLinuxAdapter(string pciId, string vendorId, string deviceId, string? name = null)
    {
        var vendor = GetPciVendorName(vendorId);
        if (vendor.Length == 0 && name is null)
            return null;

        var adapter = CreateAdapter(name ?? $"{vendor} GPU ({vendorId}/{deviceId.ToLowerInvariant()})", vendor);
        if (adapter is null)
            return null;

        adapter.PciId = pciId;
        // Radeon 610M APUs can appear as generic AMD devices without a current PCI database.
        if (vendorId.Equals("0x1002", StringComparison.OrdinalIgnoreCase) &&
            deviceId.ToLowerInvariant() is "0x13c0" or "0x1506" or "0x164e")
            adapter.Type = GpuLaunchPreference.Integrated;

        return adapter;
    }

    private static List<GpuAdapterInfo> DetectMacOS()
    {
        var output = RunProcess("system_profiler", "SPDisplaysDataType -detailLevel mini");
        return Regex.Matches(output, @"Chipset Model:\s*(.+)", RegexOptions.IgnoreCase)
            .Select(match => match.Groups[1].Value.Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => CreateAdapter(name, ExtractVendor(name)))
            .Where(adapter => adapter is not null)
            .Select(adapter => adapter!)
            .ToList();
    }

    private static GpuAdapterInfo? CreateAdapter(string name, string vendor)
    {
        if (IsVirtualAdapter(name))
            return null;

        return new GpuAdapterInfo
        {
            Name = name,
            Vendor = string.IsNullOrWhiteSpace(vendor) ? ExtractVendor(name) : vendor,
            Type = Classify(name)
        };
    }

    internal static bool IsVirtualAdapter(string name)
    {
        var value = name.ToLowerInvariant();
        return value.Contains("microsoft basic") ||
               value.Contains("hyper-v") ||
               value.Contains("vmware") ||
               value.Contains("virtualbox") ||
               value.Contains("parallels") ||
               value.Contains("qxl") ||
               value.Contains("indirect display") ||
               value.Contains("llvmpipe") ||
               value.Contains("softpipe");
    }

    internal static string Classify(string name)
    {
        var value = name.ToLowerInvariant();

        // Discrete lineups that would otherwise trip the vendor or integrated heuristics
        if (value.Contains("arc") || value.Contains(" rx"))
            return "dedicated";

        if (value.Contains("intel") ||
            value.Contains("apple m") ||
            value.Contains("apple gpu") ||
            value.Contains("vega 3") ||
            value.Contains("vega 6") ||
            value.Contains("vega 7") ||
            value.Contains("vega 8"))
        {
            return "integrated";
        }

        if (value.Contains("radeon") &&
            (value.Contains("graphics") ||
             Regex.IsMatch(value, @"radeon( \(tm\))?\s*\d{3}m\b", RegexOptions.IgnoreCase)))
        {
            return "integrated";
        }

        return "dedicated";
    }

    private static string ExtractVendor(string name)
    {
        var value = name.ToLowerInvariant();
        if (value.Contains("nvidia")) return "NVIDIA";
        if (value.Contains("amd") || value.Contains("ati") || value.Contains("radeon")) return "AMD";
        if (value.Contains("intel")) return "Intel";
        if (value.Contains("apple")) return "Apple";
        return string.Empty;
    }

    private static string RunProcess(string executable, string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            process.Start();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000))
                process.Kill(true);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }
}

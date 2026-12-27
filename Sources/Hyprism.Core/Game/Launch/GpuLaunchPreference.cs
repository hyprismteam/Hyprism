// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.RegularExpressions;
using Hyprism.Core.Application.Ports;

namespace Hyprism.Core.Game.Launch;

/// <summary>
/// Resolves the stored GPU preference into a concrete adapter. Stored values are
/// "auto", the legacy "dedicated"/"integrated" types, or an adapter key
/// ("pci:&lt;id&gt;" when the platform exposes it, otherwise the card name)
/// </summary>
public static class GpuLaunchPreference
{
    /// <summary>Preference value that lets the operating system choose the adapter</summary>
    public const string Auto = "auto";
    /// <summary>Legacy preference value for a dedicated adapter</summary>
    public const string Dedicated = "dedicated";
    /// <summary>Legacy preference value for an integrated adapter</summary>
    public const string Integrated = "integrated";

    /// <summary>Determines whether a preference requests automatic adapter selection</summary>
    /// <param name="preference">Stored GPU preference value</param>
    /// <returns><see langword="true"/> for an empty value or the <c>auto</c> value</returns>
    public static bool IsAuto(string? preference)
        => string.IsNullOrWhiteSpace(preference) ||
           string.Equals(preference.Trim(), Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Expands the default PCI domain omitted by lspci.
    /// </summary>
    /// <param name="id">A PCI address with or without the domain.</param>
    /// <returns>The full lowercase PCI address, or an empty string for invalid input.</returns>
    public static string NormalizePciId(string? id)
    {
        const string address = @"\A(?:[0-9a-f]{4}:)?[0-9a-f]{2}:[01][0-9a-f]\.[0-7]\z";
        if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, address, RegexOptions.IgnoreCase))
            return string.Empty;

        return (id.Length == 7 ? "0000:" + id : id).ToLowerInvariant();
    }

    /// <summary>
    /// Returns the adapter selected by a per-adapter preference value, or null when the
    /// preference is a legacy type value or does not match any detected adapter
    /// </summary>
    /// <returns>The matching adapter, or null when unavailable</returns>
    public static GpuAdapterInfo? FindAdapter(
        string? preference,
        IReadOnlyList<GpuAdapterInfo> adapters)
    {
        var value = preference?.Trim();
        if (string.IsNullOrEmpty(value) || IsAuto(value) ||
            value.Equals(Dedicated, StringComparison.OrdinalIgnoreCase) ||
            value.Equals(Integrated, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (value.StartsWith("pci:", StringComparison.OrdinalIgnoreCase))
        {
            var id = NormalizePciId(value[4..]);
            return id.Length == 0 ? null : adapters.FirstOrDefault(adapter => NormalizePciId(adapter.PciId) == id);
        }

        return adapters.FirstOrDefault(adapter => string.Equals(adapter.Name, value, StringComparison.Ordinal));
    }

    /// <summary>
    /// Builds the stable preference value for an adapter
    /// </summary>
    /// <returns>The normalized adapter value</returns>
    public static string AdapterValue(GpuAdapterInfo adapter)
        => string.IsNullOrWhiteSpace(adapter.PciId)
            ? adapter.Name
            : $"pci:{adapter.PciId}";
}

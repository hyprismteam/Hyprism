// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Desktop.Platform;
using Xunit;

namespace Hyprism.Desktop.Tests;

public sealed class LinuxGpuProviderTests : IDisposable
{
    private readonly DirectoryInfo _drm = Directory.CreateTempSubdirectory("hyprism-drm-");

    [Theory]
    [InlineData("")]
    [InlineData("0000:")]
    public void MatchesPciFunctionsEvenWhenTheDefaultDomainIsOmitted(string domain)
    {
        AddCard("card0", "0000:0d:00.0", "0x1002", "0x13c0");
        AddCard("card1", "0000:01:00.0", "0x10de", "0x2c05");
        var adapters = GpuProvider.DetectLinux(_drm.FullName, $"""
            {domain}01:00.0 3D controller [0302]: NVIDIA Corporation GB203 [GeForce RTX 5070 Ti] [10de:2c05] (rev a1)
            {domain}0D:00.0 VGA compatible controller [0300]: Advanced Micro Devices, Inc. [AMD/ATI] Granite Ridge [Radeon 610M] [1002:13c0] (rev c6)
            0001:0d:00.0 Display controller [0380]: AMD Radeon RX 7800 XT [1002:747e]
            """);

        Assert.Equal(2, adapters.Count);
        var amd = Assert.Single(adapters, card => card.Type == "integrated");
        Assert.Equal("0000:0d:00.0", amd.PciId);
        Assert.EndsWith("[Radeon 610M]", amd.Name);
        var nvidia = Assert.Single(adapters, card => card.Type == "dedicated");
        Assert.Equal("0000:01:00.0", nvidia.PciId);
        Assert.Equal("NVIDIA", nvidia.Vendor);
        Assert.EndsWith("[GeForce RTX 5070 Ti]", nvidia.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0000:0d:00.0 VGA compatible controller [0300]: AMD Device [1002:13c0]")]
    public void MissingPciNamesDoNotTurnTheRyzenGpuIntoADiscreteCard(string output)
    {
        AddCard("card0", "0000:0d:00.0", "0x1002", "0x13C0");
        AddCard("card1", "0000:01:00.0", "0x10de", "0x2c05");
        AddCard("card2", "0000:08:00.0", "0x1002", "0x73bf");
        var adapters = GpuProvider.DetectLinux(_drm.FullName, output);

        Assert.Equal("0000:0d:00.0", Assert.Single(adapters, card => card.Type == "integrated").PciId);
        Assert.Contains(adapters, card => card.Vendor == "NVIDIA" && card.Type == "dedicated");
        Assert.Contains(adapters, card => card.Vendor == "AMD" && card.Type == "dedicated");
    }

    [Fact]
    public void LspciAloneKeepsDomainsAndUsesModelNamesForOtherIntegratedGpus()
    {
        var adapters = GpuProvider.DetectLinux(_drm.FullName, """
            000a:2b:1f.0 Display controller [0380]: AMD Radeon 780M [1002:15bf]
            0000:2b:1f.0 VGA compatible controller [0300]: AMD Radeon RX 7800 XT [1002:747e]
            0000:2b:1f.1 Audio device [0403]: AMD Audio [1002:ab30]
            """);
        Assert.Equal(2, adapters.Count);
        Assert.Equal("000a:2b:1f.0", Assert.Single(adapters, card => card.Type == "integrated").PciId);
        Assert.Equal("0000:2b:1f.0", Assert.Single(adapters, card => card.Type == "dedicated").PciId);
    }

    [Fact]
    public void WithoutUeventTheDeviceLinkIdentifiesTheGpuBehindPciBridges()
    {
        if (OperatingSystem.IsWindows())
            return;

        var target = _drm.CreateSubdirectory("devices/0000:00:03.1/0000:08:00.0");
        File.WriteAllText(Path.Combine(target.FullName, "vendor"), "0x1002");
        File.WriteAllText(Path.Combine(target.FullName, "device"), "0x73bf");
        Directory.CreateSymbolicLink(Path.Combine(_drm.CreateSubdirectory("card0").FullName, "device"), target.FullName);

        Assert.Equal("0000:08:00.0", Assert.Single(GpuProvider.DetectLinux(_drm.FullName, "")).PciId);
    }

    private void AddCard(string card, string slot, string vendor, string device)
    {
        var path = _drm.CreateSubdirectory(Path.Combine(card, "device")).FullName;
        File.WriteAllText(Path.Combine(path, "vendor"), vendor);
        File.WriteAllText(Path.Combine(path, "device"), device);
        File.WriteAllText(Path.Combine(path, "uevent"), $"PCI_SLOT_NAME={slot}\nPCI_CLASS=30000\n");
    }

    public void Dispose() => _drm.Delete(recursive: true);
}

// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core.Application.Ports;
using Hyprism.Core.Game.Launch;

namespace Hyprism.Core.Tests.Game.Launch;

public sealed class GpuEnvironmentTests
{
    private static readonly GpuAdapterInfo Ryzen = new() { Vendor = "AMD", Type = "integrated", PciId = "0000:0d:00.0" };
    private static readonly GpuAdapterInfo Rtx = new() { Vendor = "NVIDIA", Type = "dedicated", PciId = "0000:01:00.0" };

    [Theory]
    [InlineData("dedicated")]
    [InlineData("pci:01:00.0")]
    public void RyzenBeforeNvidiaSelectsTheNvidiaDevice(string preference)
    {
        var script = BuildScript(preference, Ryzen, Rtx);

        Assert.Contains("export DRI_PRIME=pci-0000_01_00_0", script);
        Assert.Contains("export __NV_PRIME_RENDER_OFFLOAD=1", script);
        Assert.Contains("export __GLX_VENDOR_LIBRARY_NAME=nvidia", script);
    }

    [Fact]
    public void DedicatedDoesNotPreferNvidiaOverAnEarlierDiscreteRadeon()
    {
        var radeon = new GpuAdapterInfo { Vendor = "AMD", Type = "dedicated", PciId = "000a:2b:1f.0" };
        var script = BuildScript("dedicated", radeon, Rtx);

        Assert.Contains("export DRI_PRIME=pci-000a_2b_1f_0", script);
        Assert.DoesNotContain("nvidia", script);
    }

    [Theory]
    [InlineData("pci:0D:00.0")]
    [InlineData("integrated")]
    public void IntegratedSelectionStillDisablesNvidiaOffload(string preference)
    {
        var script = BuildScript(preference, Ryzen, Rtx);

        Assert.Contains("export DRI_PRIME=0", script);
        Assert.Contains("export __NV_PRIME_RENDER_OFFLOAD=0", script);
    }

    [Fact]
    public void IntegratedOnlyAndAutoDoNotForceAnUnavailableGpu()
    {
        Assert.DoesNotContain("export ", BuildScript("dedicated", Ryzen));
        Assert.DoesNotContain("export ", BuildScript("auto", Ryzen, Rtx));
    }

    private static string BuildScript(string preference, params GpuAdapterInfo[] adapters)
    {
        var provider = new Mock<IGpuProvider>();
        provider.Setup(p => p.GetAdapters()).Returns(adapters.ToList());
        return GameLauncher.BuildGpuEnvLines(preference, provider.Object);
    }
}

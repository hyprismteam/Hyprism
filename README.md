<!--
Copyright (C) 2026 Hyprism Launcher
SPDX-License-Identifier: GPL-3.0-only
-->

<img src="https://raw.githubusercontent.com/hyprismteam/Hyprism/refs/heads/main/Sources/Hyprism.Desktop/Assets/Images/banner.svg" alt="Hyprism Banner" height="128" />

  *A multiplatform Hytale launcher with mod manager and more!*

  [![Downloads](https://img.shields.io/github/downloads/hyprismteam/Hyprism/total?style=flat&logo=github&label=Downloads&color=2d3748&logoWidth=20)](https://github.com/hyprismteam/Hyprism/releases)
  [![CI](https://img.shields.io/github/actions/workflow/status/hyprismteam/Hyprism/ci.yml?branch=main&style=flat&label=CI&logo=github&logoWidth=20)](https://github.com/hyprismteam/Hyprism/actions/workflows/ci.yml)
  [![Docs](https://img.shields.io/badge/Docs-hyprism-207e5c?style=flat&logo=google-chrome&logoColor=white&logoWidth=20)](https://hyprism.org/Hyprism/docs)
  [![Discord](https://img.shields.io/badge/Discord-Join-5865F2?style=flat&logo=discord&logoColor=white&logoWidth=20)](https://discord.com/invite/ekZqTtynjp)

> [!IMPORTANT]
> Hyprism has no any connection to [PrismLauncher](https://github.com/PrismLauncher/PrismLauncher). Hyprism is an application that is being developed **INDEPENDENTLY** of the PrismLauncher project or its team

> [!NOTE]
> The launcher is switched to Avalonia UI. The current source code in `main` may contain bugs or errors. If you need the code from a previous version of the launcher, use the latest 3.x.x [release](https://github.com/hyprismteam/Hyprism/releases/tag/v3.0.3)

## Installation

You can manually download Hyprism via avaliable [Releases](https://github.com/hyprismteam/Hyprism/releases) or via single-line installer for your platform

**Windows**

```powershell
irm https://raw.githubusercontent.com/hyprismteam/Hyprism/main/Scripts/install-win.ps1 | iex
```

**Linux**
```bash
curl -fsSL https://raw.githubusercontent.com/hyprismteam/Hyprism/main/Scripts/install-linux.sh | sh
```

**macOS**

```bash
curl -fsSL https://raw.githubusercontent.com/hyprismteam/Hyprism/main/Scripts/install-macos.sh | sh
```

**Nix**

```bash
nix run 'github:hyprismteam/Hyprism?dir=Packaging/linux/flake#hyprism'
```

## Launch an instance

Open a new terminal and run `hyprism --help` to check the installation. The Windows installers and macOS shell installer register the command. If you installed by dragging the Mac app to Applications, open **Install hyprism.command** in the DMG once. See the [installation guide](https://hyprism.org/Hyprism/docs/getting-started/installation/) for portable packages and terminal setup.

Choose **Create shortcut** in the instance menu or run the following command to see each instance's ID and name.

```bash
hyprism --list-instances
```

Replace the sample ID with one from the list to launch that instance with your current profile.

```bash
hyprism --launch 6c9e3030-1109-47a2-9448-823d927bc2cc
```

Run `hyprism --list-profiles` to find profile IDs or `hyprism --current-profile` to check the active profile. Use `--profile <ID>` alone or with `--launch` to [select a profile](https://hyprism.org/Hyprism/docs/user-guide/profiles/#profile-commands) and save it for future launches.

Use `hyprism --help` for all options and `hyprism --version` for the installed version. The [instance guide](https://hyprism.org/Hyprism/docs/user-guide/instances-profiles-mods/#direct-launch) covers shortcuts and launch arguments for other game libraries.

## Build

**Requirements:**

- .NET 10.0 SDK
- Node.js 22 and npm when working on the documentation

**Build:**

```bash
# Clone the repository
git clone https://github.com/hyprismteam/Hyprism.git
cd Hyprism

# Build the application and tests
dotnet build Hyprism.slnx

# Run the launcher
dotnet run --project Sources/Hyprism.Desktop/Hyprism.Desktop.csproj
```

Hyprism uses a .NET 10 Core library and a native Avalonia 12 desktop application

## Docs

The English and Russian documentation is available on the [Hyprism documentation site](https://hyprism.org/Hyprism/docs/). Its sources live in [`Docs/content`](Docs/content)

## Credits & Contributors

Special thanks to [sanasol](https://github.com/sanasol) for maintaining and creating the [auth server](https://github.com/sanasol/hytale-auth-server)

<a href="https://github.com/hyprismteam/Hyprism/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=hyprismteam/Hyprism" alt="Contributors" />
</a>

## Donate

We support the launcher **solely with our free time** and **community feedback**. Financial support will help us continue active development in the world of Hytale!

- DonationAlerts [(Click)](https://www.donationalerts.com/r/danielfreak)
- BuyMeACoffe [(Click)](https://buymeacoffee.com/yyyumeniku)

## Legal Notice & Licenses

Hyprism is licensed under the **GNU General Public License v3.0 (GPL-3.0)**
- Full license text: [LICENSE](LICENSE)
- License texts used by project assets: [Licenses](Licenses)
- Machine-readable licensing and CI compliance: [REUSE.toml](REUSE.toml)
- Project logo and banner assets: [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), with the license text in [Licenses/CC-BY-SA-4.0.txt](Licenses/CC-BY-SA-4.0.txt)

### Unofficial Product
**Hyprism** is an unofficial, open-source launcher for Hytale. This project is **not** affiliated with, endorsed by, sponsored by, or approved by **Hypixel Studios**, **Riot Games**, or any of their affiliates

### Intellectual Property
"Hytale", "Hypixel Studios", and strictly related logos and assets are trademarks or registered trademarks of **Hypixel Studios Inc**. All rights reserved by their respective owners. usage of this software is subject to the terms of the [Hytale End-User License Agreement (EULA)](https://hytale.com/eula)

### Game Files & Distribution

**Hyprism** acts solely as a client-side tool to facilitate the downloading and launching process. It does not host, modify, or distribute original game files directly

1. **Official Authentication (Default):** By default, Hyprism implements the standard Hytale authentication protocol. Users with a valid license can download unmodified game images directly from official servers, identical to the official launcher process
2. **Custom Third-Party Mirrors (User-Configured):** Hyprism does not include, provide, or pre-configure any third-party download mirrors. The software merely provides a technical capability for users to manually add custom mirror URLs at their own discretion

The developers of Hyprism constitute no control over the content hosted on any user-added external mirrors. The responsibility for choosing a download source and ensuring compliance with the [Hytale EULA](https://hytale.com/eula) and applicable copyright laws rests entirely with the end-user

### Third-Party Components

Hyprism depends on third-party libraries distributed under licenses including MIT, Apache-2.0, BSD-style licenses, and CC-BY-4.0

<div align="center">
  <sub>Made with ❤️ by the Hyprism Community</sub>
</div>

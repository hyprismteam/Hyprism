#!/bin/bash

# Copyright (C) 2026 Hyprism Launcher
# SPDX-License-Identifier: GPL-3.0-only

set -euo pipefail

tmp="$(mktemp -d "${TMPDIR:-/tmp}/hyprism-command.XXXXXX")"
mount="$tmp/dmg"
mounted=0
cleanup() {
    if [ "$mounted" -eq 1 ]; then
        hdiutil detach "$mount" -force
    fi
    rm -rf "$tmp"
}
trap cleanup EXIT

export HOME="$tmp/Test User" SHELL=/bin/zsh
export ZDOTDIR="$HOME" HYPRISM_DATA="$HOME/data"
mkdir -p "$mount" "$HOME/Applications" "$HYPRISM_DATA"
hdiutil attach "$1" -nobrowse -readonly -mountpoint "$mount"
mounted=1
app="$HOME/Applications/Hyprism Launcher.app"
ditto "$mount/Hyprism Launcher.app" "$app"
test -x "$mount/Install hyprism.command"
"$mount/Install hyprism.command"
"$mount/Install hyprism.command"
test "$(grep -c '# Hyprism' "$HOME/.zshrc")" -eq 1
hdiutil detach "$mount"
mounted=0

test "$("$HOME/.local/bin/hyprism" --version)" = "$("$app/Contents/MacOS/Hyprism Launcher" --version)"
help="$(/bin/zsh -ic 'hyprism --help')"
[[ "$help" == *--list-profiles* ]]

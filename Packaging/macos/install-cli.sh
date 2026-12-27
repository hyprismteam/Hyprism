#!/bin/sh

# Copyright (C) 2026 Hyprism Launcher
# SPDX-License-Identifier: GPL-3.0-only

set -eu

: "${HOME:?HOME is not set}"
bundle="Hyprism Launcher.app"
executable="Contents/MacOS/Hyprism Launcher"
app="${1:-/Applications/$bundle}"
if [ "$#" -eq 0 ] && [ ! -x "$app/$executable" ]; then
    app="$HOME/Applications/$bundle"
fi
if [ ! -x "$app/$executable" ]; then
    echo "Copy $bundle to Applications before installing the hyprism command." >&2
    exit 1
fi

target="$(cd "$app" && pwd -P)/$executable"
bin_dir="$HOME/.local/bin"
link="$bin_dir/hyprism"
mkdir -p "$bin_dir"
if [ -L "$link" ]; then
    case "$(readlink "$link")" in
        "$target") ;;
        */"$bundle/$executable") ln -sfn "$target" "$link" ;;
        *) echo "Refusing to replace an unrelated link at $link" >&2; exit 1 ;;
    esac
elif [ -e "$link" ]; then
    echo "Refusing to replace an existing file at $link" >&2
    exit 1
else
    ln -s "$target" "$link"
fi

case ":${PATH:-}:" in
    *":$bin_dir:"*) ;;
    *)
        # Expand HOME and PATH when the new shell starts, not during installation.
        # shellcheck disable=SC2016
        entry='case ":$PATH:" in *":$HOME/.local/bin:"*) ;; *) export PATH="$PATH:$HOME/.local/bin" ;; esac # Hyprism'
        case "${SHELL:-/bin/zsh}" in
            */zsh) profile="${ZDOTDIR:-$HOME}/.zshrc" ;;
            */bash)
                profile="$HOME/.bash_profile"
                for file in .bash_profile .bash_login .profile; do
                    if [ -f "$HOME/$file" ]; then profile="$HOME/$file"; break; fi
                done
                ;;
            */fish)
                profile="${XDG_CONFIG_HOME:-$HOME/.config}/fish/conf.d/hyprism.fish"
                # shellcheck disable=SC2016
                entry='contains -- "$HOME/.local/bin" $PATH; or set -gx PATH $PATH "$HOME/.local/bin"'
                ;;
            *) profile="$HOME/.profile" ;;
        esac
        mkdir -p "$(dirname "$profile")"
        if ! grep -Fqx "$entry" "$profile" 2>/dev/null; then
            printf '\n%s\n' "$entry" >> "$profile"
            echo "[+] Added $bin_dir to PATH in $profile"
        fi
        ;;
esac
echo "[+] Installed $link. Open a new terminal and run hyprism --help."

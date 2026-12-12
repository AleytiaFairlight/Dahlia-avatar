#!/usr/bin/env bash
# Fetches the Godot addons the Kirie desktop app needs to compile, without the
# Godot editor: addons/ is gitignored and kirie build downloads them, but CI's
# Kirie job builds the .NET project directly with dotnet build.
#
# Only addons with C# sources matter here (addons/kirie ships KirieClient.cs,
# which GdKirie.EventaAdapter's bridge references). The GDScript-only addons
# (kirie_notifications, kirie_tray) and godot_cef are left out.
#
# Usage: bash avatar/apps/stage-tamagotchi-kirie/scripts/fetch-godot-addons.sh
# May run from any directory.
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
app_dir="$(dirname "$script_dir")"
dest_dir="$app_dir/addons"

# The kirie npm package version selects the matching addon release.
kirie_version="$(python3 -c "import json; d=json.load(open('$app_dir/package.json')); print((d.get('dependencies', {}) or {}).get('kirie') or d.get('devDependencies', {}).get('kirie'))" | sed 's/^[\^~]//')"
url="https://github.com/gd-kirie/gd-kirie/releases/download/v${kirie_version}/kirie-addon.zip"

tmp_dir="$(mktemp -d)"
trap 'rm -rf "$tmp_dir"' EXIT
echo "Fetching kirie addon v${kirie_version}..."
curl -fsSL --retry 3 -o "$tmp_dir/kirie-addon.zip" "$url"
unzip -oq "$tmp_dir/kirie-addon.zip" -d "$tmp_dir"
mkdir -p "$dest_dir"
rm -rf "$dest_dir/kirie"
cp -r "$tmp_dir/addons/kirie" "$dest_dir/kirie"
test -f "$dest_dir/kirie/csharp/KirieClient.cs" || {
  echo "fetch-godot-addons: KirieClient.cs missing after extract" >&2
  exit 1
}
echo "addons/kirie ready."

#!/usr/bin/env bash
# Builds the upload zip for Hexium or Thunderstore: manifest.json, README.md, icon.png and plugins/FarBases.dll.
# Each version goes to its own folder, dist/<version>/, with its checksum and the commit it was built from. An existing
# version is never rebuilt, since the sites accept each version number only once: raise Version in src/Plugin.cs.
#
#   tools/package.sh
set -euo pipefail

repo="$(dirname "$(dirname "$(readlink -f "$0")")")"
version="$(sed -n 's/.*public const string Version = "\([^"]*\)".*/\1/p' "$repo/src/Plugin.cs")"
[[ -n "$version" ]] || { echo "No Version in src/Plugin.cs" >&2; exit 1; }
out="$repo/dist/$version"
[[ ! -e "$out" ]] || { echo "$out exists; raise Version in src/Plugin.cs for a new release." >&2; exit 1; }
if [[ -n "$(git -C "$repo" status --porcelain)" ]]; then
    echo "Commit your changes first, so the zip matches a commit." >&2
    exit 1
fi

dotnet="${DOTNET:-dotnet}"
"$dotnet" build "$repo/FarBases.csproj" -c Release -nologo -v quiet -p:PluginDeployDir= -p:ScriptsDeployDir= > /dev/null

stage="$out/stage"
mkdir -p "$stage/plugins"
cp "$repo/bin/Release/netstandard2.1/FarBases.dll" "$stage/plugins/"
cp "$repo/README.md" "$repo/package/icon.png" "$stage/"
cat > "$stage/manifest.json" <<EOF
{
  "name": "FarBases",
  "version_number": "$version",
  "website_url": "https://github.com/saxonthune-modding/valheim-farbases",
  "description": "Shows every player-built base on a server from far away, as simple flat-coloured models. Needed on the server and on each player.",
  "dependencies": ["denikson-BepInExPack_Valheim-5.4.2333"]
}
EOF

zip="$out/FarBases-$version.zip"
(cd "$stage" && zip -q -X -r "$zip" manifest.json README.md icon.png plugins)
rm -rf "$stage"
(cd "$out" && sha256sum "$(basename "$zip")" > SHA256SUMS)
cat > "$out/build.txt" <<EOF
version: $version
commit: $(git -C "$repo" rev-parse HEAD)
built: $(date -u +%Y-%m-%dT%H:%M:%SZ)
dotnet: $("$dotnet" --version)
EOF
echo "$zip"
cat "$out/SHA256SUMS"

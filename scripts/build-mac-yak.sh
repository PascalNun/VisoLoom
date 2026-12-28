#!/bin/bash
set -euo pipefail

repo_root=$(cd -P "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

if [[ $# -ne 4 ]]; then
    echo "Usage: $0 <prerelease_semver> <portable_python_tree> <pinned_metal_executable> <output_dir>" >&2
    exit 1
fi

prerelease_semver=$1
portable_python_tree=$2
pinned_metal_executable=$3
output_dir=$4

# Require Darwin/arm64.
[[ $(uname -s) == Darwin ]] || { echo "This script requires macOS (Darwin)" >&2; exit 1; }
[[ $(uname -m) == arm64 ]] || { echo "This script requires Apple Silicon (arm64)" >&2; exit 1; }

# Explicit prerelease regex safe for YAML and filenames.
if [[ ! $prerelease_semver =~ ^[0-9]+\.[0-9]+\.[0-9]+-[0-9A-Za-z.-]+$ ]]; then
    echo "Invalid prerelease SemVer: $prerelease_semver" >&2
    echo "Expected: MAJOR.MINOR.PATCH-PRERELEASE (e.g. 1.2.3-beta.1)" >&2
    exit 1
fi

# Resolve all user inputs to absolute paths before cd.
[[ -d $portable_python_tree ]] || { echo "portable Python tree not found: $portable_python_tree" >&2; exit 1; }
portable_python_tree=$(cd "$portable_python_tree" && pwd)

[[ -f $pinned_metal_executable ]] || { echo "pinned Metal executable not found: $pinned_metal_executable" >&2; exit 1; }
pinned_metal_executable=$(cd "$(dirname "$pinned_metal_executable")" && pwd)/$(basename "$pinned_metal_executable")

mkdir -p -- "$output_dir"
output_dir=$(cd "$output_dir" && pwd)

: ${YAK:=/Applications/Rhino 8.app/Contents/Resources/bin/yak}
: ${DOTNET:=dotnet}
command -v -- "$DOTNET" >/dev/null 2>&1 || { echo "dotnet not found: $DOTNET" >&2; exit 1; }
[[ -x $YAK ]] || { echo "yak not found or not executable: $YAK" >&2; exit 1; }

cd "$repo_root"

stage_dir=$(mktemp -d)
trap 'rm -rf "$stage_dir"' EXIT

# Build only the Plugin project, locked.
"$DOTNET" restore src/VisoLoom.Plugin/VisoLoom.Plugin.csproj --locked-mode
"$DOTNET" build src/VisoLoom.Plugin/VisoLoom.Plugin.csproj --configuration Release --no-restore

build_folder=src/VisoLoom.Plugin/bin/Release/net7.0
for pattern in RhinoCommon.* Rhino.UI.* Eto.* Ed.Eto.* System.Drawing.Common.* Microsoft.Win32.SystemEvents.*; do
    for match in "$build_folder"/$pattern; do
        [[ -e $match ]] && { echo "Rhino runtime assembly found: $match" >&2; exit 1; }
    done
done

for name in VisoLoom.rhp VisoLoom.deps.json VisoLoom.runtimeconfig.json \
    VisoLoom.Core.dll VisoLoom.Protocol.dll VisoLoom.Providers.dll; do
    cp -- "$build_folder/$name" "$stage_dir/"
done

engine_host=$stage_dir/engine-host
mkdir -p -- "$engine_host"

# Self-contained publish of the server project; no duplicated restore.
"$DOTNET" publish server/VisoLoom.ReferenceServer/VisoLoom.ReferenceServer.csproj \
    -c Release \
    -r osx-arm64 \
    --self-contained true \
    -p:RestorePackagesWithLockFile=false \
    -p:NuGetLockFilePath=yak.internal.lock.json \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$engine_host"

# Validate the portable Python tree: standalone, no dev venv.
[[ ! -f $portable_python_tree/pyvenv.cfg ]] || { echo "portable Python tree must not be a venv (pyvenv.cfg found)" >&2; exit 1; }
[[ -f $portable_python_tree/bin/python3 ]] || { echo "bin/python3 not found in portable Python tree" >&2; exit 1; }

python_lib_dirs=("$portable_python_tree"/lib/python*)
[[ -f ${python_lib_dirs[0]}/LICENSE.txt ]] || { echo "lib/python*/LICENSE.txt not found in portable Python tree" >&2; exit 1; }

# Verify import ssl works in isolated mode and external certs are present.
"$portable_python_tree/bin/python3" -I -c "
import ssl, os
ctx = ssl.create_default_context()
paths = ssl.get_default_verify_paths()
cert_files = [p for p in (paths.cafile, paths.capath) if p and os.path.exists(p)]
assert cert_files, 'No external CA certificates found'
" || { echo "SSL validation failed: import ssl with -I or external certs missing" >&2; exit 1; }

python_dest=$engine_host/python
mkdir -p -- "$python_dest/bin" "$python_dest/lib"

# Copy only bin/python3, materializing any symlink.
cp -pL -- "$portable_python_tree/bin/python3" "$python_dest/bin/python3"
chmod +x "$python_dest/bin/python3"

# Copy the lib tree, excluding site-packages and __pycache__.
rsync -aL --exclude=site-packages --exclude=__pycache__ \
    "$portable_python_tree/lib/" "$python_dest/lib/"

engine_dest=$engine_host/engine
mkdir -p "$engine_dest"
for helper in engine/*.py; do
    [[ $helper == engine/prepare_model.py ]] || cp "$helper" "$engine_dest/"
done

metal_dest_dir=$engine_host/engine/bin/darwin-arm64
mkdir -p -- "$metal_dest_dir"
metal_dest=$metal_dest_dir/sd-cli
cp -- "$pinned_metal_executable" "$metal_dest"
chmod +x "$metal_dest"
expected_sha=3b4d9683b79ca8626288715fc9b7b07c047c4ebcb75a7e7e6cf38403b0a0d345
actual_sha=$(shasum -a 256 -- "$metal_dest" | cut -d' ' -f1)
[[ $actual_sha == $expected_sha ]] || { echo "SHA256 mismatch for Metal executable" >&2; exit 1; }

# Copy LICENSE into stage if present.
cp -- LICENSE "$stage_dir/LICENSE"

printf '%s\n' 'Internal package. Review redistribution notices and minimum macOS support before publication.'

# Build manifest with authors as a YAML list; no unknown fields.
cat > "$stage_dir/manifest.yml" <<EOF
name: VisoLoom
authors:
  - Pascal Nünninghoff
description: Rhino Yak package for VisoLoom
version: $prerelease_semver
url: https://github.com/pascalnun/VisoLoom
EOF

# Rhino 8 Yak supports only: yak build --platform mac [--version]
# Run from the stage directory, then move the generated *.yak to output.
(
    cd "$stage_dir"
    "$YAK" build --platform mac --version "$prerelease_semver"
)

generated_yak=$(find "$stage_dir" -maxdepth 1 -name '*.yak' -type f | head -n 1)
[[ -n $generated_yak ]] || { echo "yak build did not produce a .yak file" >&2; exit 1; }
yak_filename=$(basename "$generated_yak")
dest=$output_dir/$yak_filename
[[ ! -e $dest ]] || { echo "Output file already exists: $dest" >&2; exit 1; }
mv -- "$generated_yak" "$dest"
echo "$dest"

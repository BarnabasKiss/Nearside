#!/usr/bin/env bash
# Builds the engine (libNearsideBridge.so) and, if it's there, the app.
#
#   linux/scripts/build.sh            debug
#   linux/scripts/build.sh --release  release
#
# The app's build copies libNearsideBridge.so next to it (Nearside.csproj); this adds the Swift
# runtime it links (found with ldd), so the output folder runs on its own, and phone-app.apk and
# phone-app.version from linux/build (fetch-apk.sh) if they're there, so the app can install the
# phone app.
set -euo pipefail

configuration=debug
for arg in "$@"; do
    case $arg in
        --release) configuration=release ;;
        *) echo "usage: $0 [--release]" >&2; exit 2 ;;
    esac
done

linux=$(cd "$(dirname "$0")/.." && pwd)
cd "$linux"

echo "==> Swift ($configuration)"
swift build -c "$configuration"
bridge="$linux/.build/$configuration/libNearsideBridge.so"
[ -f "$bridge" ] || { echo "error: $bridge wasn't built" >&2; exit 1; }

project="$linux/App/Nearside.csproj"
if [ ! -f "$project" ]; then
    echo "No app yet ($project): built the engine only."
    exit 0
fi

dotnet_configuration=Debug
[ "$configuration" = release ] && dotnet_configuration=Release
echo "==> App ($dotnet_configuration)"
dotnet build "$project" -c "$dotnet_configuration" -p:SwiftConfiguration="$configuration"
output=$(dotnet msbuild "$project" -nologo -getProperty:TargetDir -p:Configuration="$dotnet_configuration" -p:SwiftConfiguration="$configuration" | tail -n 1)
[ -d "$output" ] || { echo "error: the app's output folder ($output) isn't there" >&2; exit 1; }
cp -f "$bridge" "$output/"

# The Swift runtime: what the bridge links that isn't the system's C and C++ libraries. Found
# beside it first ($ORIGIN is in its RUNPATH).
echo "==> Swift runtime into $output"
ldd "$bridge" | awk '$2 == "=>" && $3 ~ /^\// { print $3 }' | while read -r library; do
    case $(basename "$library") in
        libswift*|lib_swift*|libdispatch.so*|libBlocksRuntime.so*|libFoundation*|lib_Foundation*|libicu*swift*)
            cp -fL "$library" "$output/" ;;
    esac
done

for file in phone-app.apk phone-app.version; do
    [ -f "$linux/build/$file" ] && cp -f "$linux/build/$file" "$output/"
done
echo "Built: $output"

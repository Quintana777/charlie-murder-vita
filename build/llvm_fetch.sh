#!/bin/bash
# Charlie Murder rebuild: fetch + unpack the official Mono LLVM 16 packages for a linux-x64 host (what dotnet/runtime v8's
# src/mono/llvm/llvm-init.proj restores; same version as Shepherd's vita/llvm/fetch-llvm.sh, which takes the osx-arm64 ones).
# -> ~/cm-work/llvm/pkgs (nupkgs + sha256 recorded on first fetch), ~/cm-work/llvm/sdk (bin/llc, bin/opt, include/, lib/*.a)
set -e
L=$HOME/cm-work/llvm
V=16.0.5-alpha.1.25311.1
F=https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet8/nuget/v3/flat2
mkdir -p "$L/pkgs" "$L/sdk"
for p in sdk tools; do
  n=runtime.linux-x64.microsoft.netcore.runtime.mono.llvm.$p
  f="$L/pkgs/$n.$V.nupkg"
  [ -f "$f" ] || { echo "$f missing: run llvm_fetch_parallel.sh first"; exit 1; }
  s=$(sha256sum "$f" | cut -d' ' -f1)
  if [ -f "$f.sha256" ]; then [ "$(cat "$f.sha256")" = "$s" ] || { echo "$f: sha256 changed"; exit 1; }; else echo "$s" > "$f.sha256"; fi
  echo "$n: $(stat -c %s "$f") bytes, sha256 $s"
  rm -rf "$L/pkgs/x-$p" && mkdir -p "$L/pkgs/x-$p" && python3 -I -c "import zipfile,sys; z=zipfile.ZipFile(sys.argv[1]); b=z.testzip(); assert b is None, b; z.extractall(sys.argv[2])" "$f" "$L/pkgs/x-$p"
  ls "$L/pkgs/x-$p/tools"
  cp -R "$L/pkgs/x-$p/tools/linux-x64/." "$L/sdk/"
done
chmod +x "$L/sdk/bin/"* 2>/dev/null || true
grep MONO_API_VERSION "$L/sdk/include/llvm/Config/llvm-config.h" || true
"$L/sdk/bin/llc" --version | sed -n '1,3p'
"$L/sdk/bin/llc" --version | grep -i -E 'arm|thumb' | head -3
du -sh "$L/sdk"

#!/bin/bash
# Parallel ranged download of the two Mono LLVM nupkgs (the feed gives ~40 KB/s per connection): 8 ranges per file,
# each resumable; joined into the .nupkg that llvm_fetch.sh then verifies and unpacks.
set -e
L=$HOME/cm-work/llvm/pkgs
V=16.0.5-alpha.1.25311.1
F=https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet8/nuget/v3/flat2
N=${N:-8}
mkdir -p $L
for p in sdk tools; do
  n=runtime.linux-x64.microsoft.netcore.runtime.mono.llvm.$p
  f="$L/$n.$V.nupkg"; u="$F/$n/$V/$n.$V.nupkg"
  [ -f "$f" ] && { echo "$n: present"; continue; }
  size=$(curl -sL --max-time 60 -r 0-0 -o /dev/null -D - "$u" | grep -i '^content-range' | tail -1 | sed 's#.*/##' | tr -d '\r')
  [ -n "$size" ] || { echo "no size for $n"; exit 1; }
  chunk=$(( (size + N - 1) / N ))
  pids=()
  for i in $(seq 0 $((N - 1))); do
    a=$(( i * chunk )); b=$(( a + chunk - 1 )); [ $b -ge $size ] && b=$(( size - 1 ))
    part="$f.p$i"
    ( want=$(( b - a + 1 ))
      for try in 1 2 3 4 5 6 7 8; do
        have=$( [ -f "$part" ] && stat -c %s "$part" || echo 0 )
        [ "$have" -ge "$want" ] && break
        curl -sfL --max-time 3600 -r $(( a + have ))-$b "$u" >> "$part" || sleep $(( try * 5 ))
      done ) &
    pids+=($!)
  done
  for pid in "${pids[@]}"; do wait $pid; done
  : > "$f.join"
  for i in $(seq 0 $((N - 1))); do cat "$f.p$i" >> "$f.join"; done
  [ "$(stat -c %s "$f.join")" = "$size" ] || { echo "$n: size mismatch"; exit 1; }
  mv "$f.join" "$f"; rm -f "$f".p*
  echo "$n: $size bytes"
done

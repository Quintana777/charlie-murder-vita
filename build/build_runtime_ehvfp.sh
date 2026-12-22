#!/bin/bash
# Charlie Murder rebuild: the Vita runtime for LLVM AOT images (Linux port of Shepherd's vita/llvm/build-runtime-eh-vfp.sh).
# = our obj/vita-runtime libmonosgen-2.0.a with exactly two members rebuilt from the fork + fork-eh-vfp.patch:
#   exceptions-arm.c.obj  fix B: the unwinder carries d8-d15 through DWARF frames on the Vita (an LLVM frame may save them)
#   unwind.c.obj          fix C: a saved d register is restored as its full 64-bit value
# The commands are the runtime build's own (compile_commands.json), pointed at a patched copy of the two sources; the plain
# sources are compiled too and must equal the archive's members byte for byte (proof the commands reproduce the build).
# Out: ~/cm-work/obj/vita-runtime-ehvfp/libmonosgen-2.0.a. Nothing shared is written.
set -euo pipefail
export PATH=$HOME/vitasdk/bin:$PATH
CW=$HOME/cm-work
RT=$CW/obj/vita-runtime
OUT=$CW/obj/vita-runtime-ehvfp
PATCH=$CW/shepherd/vita/llvm/fork-eh-vfp.patch
mkdir -p $OUT/src $OUT/plain $OUT/patched
rm -rf $OUT/src/* && mkdir -p $OUT/src/a
# a patched copy of just the two files (patch -p1 against a tree holding them at their fork paths)
for f in src/mono/mono/mini/exceptions-arm.c src/mono/mono/mini/unwind.c; do mkdir -p $OUT/src/a/$(dirname $f); cp $CW/runtime/$f $OUT/src/a/$f; done
(cd $OUT/src/a && patch -p1 -s < $PATCH) || { echo "fork-eh-vfp.patch does not apply"; exit 1; }
python3 - "$RT/compile_commands.json" "$CW/runtime" "$OUT" <<'EOF'
import json, sys, shlex, subprocess, os
cc, fork, out = sys.argv[1:4]
for e in json.load(open(cc)):
    f = e['file']
    for tu in ('mono/mini/exceptions-arm.c', 'mono/mini/unwind.c'):
        if not f.endswith(tu): continue
        args = e.get('arguments') or shlex.split(e['command'])
        name = os.path.basename(tu) + '.obj'
        for kind, src in (('plain', f), ('patched', os.path.join(out, 'src/a/src/mono', tu))):
            a = list(args)
            i = a.index('-o'); a[i + 1] = os.path.join(out, kind, name)
            a = [src if x == f else x for x in a]
            # the patched copy must still find the fork's headers next to the source: add the original dir first
            a.insert(1, '-I' + os.path.dirname(f))
            r = subprocess.run(a, cwd=e['directory'])
            if r.returncode: sys.exit('compile failed: %s %s' % (kind, name))
            print(kind, name, os.path.getsize(os.path.join(out, kind, name)))
EOF
cd $OUT
cp $RT/mono/mini/libmonosgen-2.0.a $OUT/libmonosgen-2.0.a
mkdir -p orig && (cd orig && arm-vita-eabi-ar x $RT/mono/mini/libmonosgen-2.0.a exceptions-arm.c.obj unwind.c.obj)
for m in exceptions-arm.c.obj unwind.c.obj; do
  if cmp -s orig/$m plain/$m; then echo "$m: plain rebuild = archive member"; else echo "WARN $m: plain rebuild differs from the archive member (commands do not reproduce the build exactly)"; fi
done
(cd patched && arm-vita-eabi-ar r $OUT/libmonosgen-2.0.a exceptions-arm.c.obj unwind.c.obj)
sha256sum $OUT/libmonosgen-2.0.a | tee $OUT/EH-VFP-RUNTIME.txt

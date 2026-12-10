#!/usr/bin/env bash
# Packs the Real-ESRGAN Core ML models for your own server: one zip per .mlpackage plus models.json (names, sizes, SHA-256).
# Upload the output folder, then put the address of models.json in mac-settings.json ("ModelDownloadUrl") and use
# Preferences > Upscaling > Model > Download models. Usage: make_manifest.sh [models folder] [output folder]
set -euo pipefail
SRC="${1:-$HOME/Library/Application Support/Emberlight/Models}"
OUT="${2:-./models-upload}"
mkdir -p "$OUT"
found=0
for pkg in "$SRC"/RealESRGANx2-W8A8-*.mlpackage; do
    [ -d "$pkg" ] || continue
    rm -f "$OUT/$(basename "$pkg").zip"
    ditto -c -k --keepParent "$pkg" "$OUT/$(basename "$pkg").zip"
    found=1
done
[ "$found" = 1 ] || { echo "no RealESRGANx2-W8A8-*.mlpackage in $SRC" >&2; exit 1; }
python3 -I - "$OUT" <<'PY'
import hashlib, json, os, sys
out = sys.argv[1]
files = []
for z in sorted(f for f in os.listdir(out) if f.endswith(".mlpackage.zip")):
    data = open(os.path.join(out, z), "rb").read()
    files.append({"name": z[:-4], "url": z, "sha256": hashlib.sha256(data).hexdigest(), "size": len(data)})
with open(os.path.join(out, "models.json"), "w") as f:
    f.write('{\n  "version": 1,\n  "files": [\n')
    f.write(",\n".join("    " + json.dumps(e) for e in files))
    f.write("\n  ]\n}\n")
PY
echo "Wrote $OUT. Upload all its files to one folder; the address of models.json there is the ModelDownloadUrl."

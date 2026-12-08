"""Pick a reproducible sample of pictures from a photo library, shrink each to the size the slideshow would actually upscale
(long edge 900-1600 px), and cache them in photos/ (git-ignored) as calib_NN.jpg and heldout_NN.jpg. Reads the library only; nothing leaves the machine.
  pixi run python sample_photos.py /Volumes/immich/samuel [n_calib=48] [n_heldout=16]"""
import os, random, sys
from pathlib import Path
from PIL import Image, ImageOps

root = sys.argv[1]
n_cal = int(sys.argv[2]) if len(sys.argv) > 2 else 48
n_held = int(sys.argv[3]) if len(sys.argv) > 3 else 16
files = [os.path.join(d, f) for d, _, fs in os.walk(root) for f in fs if f.lower().endswith((".jpg", ".jpeg")) and not f.startswith(".")]
print(len(files), "jpegs found")
random.seed(7)
random.shuffle(files)
out = Path(__file__).parent / "photos"
out.mkdir(exist_ok=True)
for old in out.glob("*.jpg"): old.unlink()
done = {"calib": 0, "heldout": 0}
for path in files:
    kind = "calib" if done["calib"] < n_cal else "heldout"
    if done["heldout"] >= n_held: break
    try:
        im = ImageOps.exif_transpose(Image.open(path)).convert("RGB")
    except Exception as e:
        print("skip", e); continue
    long_edge = random.randint(900, 1600)
    s = long_edge / max(im.size)
    if s < 1: im = im.resize((round(im.width * s), round(im.height * s)), Image.LANCZOS)
    if min(im.size) < 400: continue
    im.save(out / f"{kind}_{done[kind]:02d}.jpg", quality=95)
    done[kind] += 1
print(done)

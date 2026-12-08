"""W8A8 for a converted model: int8 weights (per-channel) + int8 activations calibrated on picture crops.
  pixi run python quantize.py out/x2_256.mlpackage [--calib N] [--keep-edges] [--bright] [--tag NAME]
Calibration crops come from photos/calib_*.jpg (made by sample_photos.py), one random crop each, N pictures (default 32).
--bright: every other picture contributes its brightest of 8 random crops instead of one random crop, so the int8 ranges
cover highlights (plain random crops clipped them: bright test crops came out darker, down to 18 dB).
--keep-edges leaves the activations of the first conv and the last four (conv_up1, conv_up2, conv_hr, conv_last) in fp16.
Writes <name>_w8a8<tag>.mlpackage next to the model."""
import glob, os, random, sys
import coremltools as ct
import coremltools.optimize.coreml as cto
from PIL import Image

args = sys.argv[1:]
pkg = args.pop(0)
n = int(args[args.index("--calib") + 1]) if "--calib" in args else 32
keep_edges = "--keep-edges" in args
bright = "--bright" in args
tag = args[args.index("--tag") + 1] if "--tag" in args else ""
pics = sorted(glob.glob(os.path.join(os.path.dirname(__file__), "photos", "calib_*.jpg")))[:n]
model = ct.models.MLModel(pkg, compute_units=ct.ComputeUnit.CPU_ONLY)
c = model.get_spec().description.input[0].type.imageType
w, h = c.width, c.height
random.seed(1)
samples = []
for p in pics:
    im = Image.open(p).convert("RGB")
    if im.width < w or im.height < h: continue
    def rand_crop():
        x, y = random.randint(0, im.width - w), random.randint(0, im.height - h)
        return im.crop((x, y, x + w, y + h))
    if bright and len(samples) % 2 == 1:
        samples.append({"image": max((rand_crop() for _ in range(8)), key=lambda c: sum(c.convert("L").resize((32, 32)).getdata()))})
    else:
        samples.append({"image": rand_crop()})
print(f"{len(samples)} calibration crops of {w}x{h} from {len(pics)} pictures")
base = os.path.splitext(pkg)[0]

wcfg = cto.OptimizationConfig(global_config=cto.OpLinearQuantizerConfig(mode="linear_symmetric", dtype="int8", granularity="per_channel", weight_threshold=0))
w8 = cto.linear_quantize_weights(model, wcfg)

aglobal = cto.experimental.OpActivationLinearQuantizerConfig(mode="linear_symmetric", dtype="int8")
names = None
if keep_edges:
    ops = list(model.get_spec().mlProgram.functions["main"].block_specializations.values())[0].operations
    convs = [o.outputs[0].name for o in ops if o.type == "conv"]
    names = {n: None for n in [convs[0]] + convs[-4:]}
    print("activations kept in fp16 for", list(names))
acfg = cto.OptimizationConfig(global_config=aglobal, op_name_configs=names)
w8a8 = cto.experimental.linear_quantize_activations(w8, acfg, samples)
w8a8.save(f"{base}_w8a8{tag}.mlpackage"); print("saved", f"{base}_w8a8{tag}.mlpackage")

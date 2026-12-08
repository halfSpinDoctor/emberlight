"""Smoke test for the environment: versions, a tiny PyTorch -> Core ML conversion that is run and compared with PyTorch,
and both quantization paths (int8 weights, and int8 activations with calibration) that W8A8 needs."""
import platform
import sys
import traceback

import numpy as np

failures = 0


def stage(name):
    def wrap(fn):
        global failures
        try:
            result = fn()
            print(f"ok    {name}" + (f": {result}" if result else ""))
            return result
        except Exception:
            failures += 1
            print(f"FAIL  {name}")
            traceback.print_exc()
    return wrap


print(f"python {sys.version.split()[0]} on {platform.platform()} ({platform.machine()})")

import torch
import coremltools as ct
import coremltools.optimize.coreml as cto

print(f"torch {torch.__version__}, coremltools {ct.__version__}, numpy {np.__version__}")


class Tiny(torch.nn.Module):
    """A little conv net with a ReLU and a pixel shuffle, the kinds of ops the upscaler uses."""
    def __init__(self):
        super().__init__()
        self.a = torch.nn.Conv2d(3, 16, 3, padding=1)
        self.b = torch.nn.Conv2d(16, 12, 3, padding=1)

    def forward(self, x):
        return torch.nn.functional.pixel_shuffle(self.b(torch.relu(self.a(x))), 2)


torch.manual_seed(0)
net = Tiny().eval()
example = torch.rand(1, 3, 64, 64)
traced = torch.jit.trace(net, example)


@stage("convert to an fp16 ML program (macOS 15 target)")
def _():
    global fp16
    fp16 = ct.convert(traced, inputs=[ct.TensorType(name="x", shape=example.shape)], convert_to="mlprogram",
                      compute_precision=ct.precision.FLOAT16, minimum_deployment_target=ct.target.macOS15)
    return type(fp16).__name__


@stage("Core ML prediction matches PyTorch")
def _():
    expected = net(example).detach().numpy()
    got = next(iter(fp16.predict({"x": example.numpy()}).values()))
    err = float(np.abs(expected - got).max())
    assert err < 5e-3, f"max error {err}"
    return f"max abs error {err:.5f}"


@stage("int8 weight quantization (linear_quantize_weights)")
def _():
    global w8
    config = cto.OptimizationConfig(global_config=cto.OpLinearQuantizerConfig(
        mode="linear_symmetric", dtype="int8", granularity="per_channel", weight_threshold=0))   # 0: quantize even tiny weights
    w8 = cto.linear_quantize_weights(fp16, config)
    expected = next(iter(fp16.predict({"x": example.numpy()}).values()))
    got = next(iter(w8.predict({"x": example.numpy()}).values()))
    diff = float(np.abs(expected - got).max())
    assert diff > 0, "nothing was quantized (weights under weight_threshold are left alone; the default is 2048 elements)"
    return f"max abs difference from fp16 {diff:.5f}"


@stage("int8 activation quantization with calibration (linear_quantize_activations) -> W8A8")
def _():
    config = cto.OptimizationConfig(global_config=cto.experimental.OpActivationLinearQuantizerConfig(
        mode="linear_symmetric", dtype="int8"))
    samples = [{"x": np.random.rand(1, 3, 64, 64).astype(np.float32)} for _ in range(8)]
    a8 = cto.experimental.linear_quantize_activations(fp16, config, samples)
    w8a8 = cto.linear_quantize_weights(a8, cto.OptimizationConfig(global_config=cto.OpLinearQuantizerConfig(
        mode="linear_symmetric", dtype="int8", granularity="per_channel", weight_threshold=0)))
    expected = next(iter(fp16.predict({"x": example.numpy()}).values()))
    got = next(iter(w8a8.predict({"x": example.numpy()}).values()))
    return f"max abs difference from fp16 {float(np.abs(expected - got).max()):.5f}"


print("\nenvironment OK" if failures == 0 else f"\n{failures} stage(s) failed")
sys.exit(failures)

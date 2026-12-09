using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

// usage: bench <model.onnx> <cpu|dml|ov|cuda|trt> [device] [iters] [refIn.npy refOut.npy]
//   device: dml/cuda/trt = GPU index (try 0, 1 ... on a machine with several GPUs); ov = NPU, GPU or CPU.
//   Which providers work depends on which package the project references (see the three csproj files).
if (args.Length < 2) { Console.WriteLine("usage: bench <model.onnx> <cpu|dml|ov|cuda|trt> [device] [iters] [refIn.npy refOut.npy]"); return 2; }
var model = args[0]; var prov = args[1];
var dev = args.Length > 2 ? args[2] : "";
int iters = args.Length > 3 ? int.Parse(args[3]) : 10;
var so = new SessionOptions();
so.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
Console.WriteLine($"providers available: {string.Join(",", OrtEnv.Instance().GetAvailableProviders())}");
var sw = Stopwatch.StartNew();
switch (prov)
{
    case "cpu": break;
    case "dml": so.AppendExecutionProvider_DML(dev == "" ? 0 : int.Parse(dev)); so.EnableMemoryPattern = false; so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL; break;
    case "ov": so.AppendExecutionProvider("OpenVINO", new Dictionary<string, string> { ["device_type"] = dev == "" ? "GPU" : dev }); break;
    case "cuda": so.AppendExecutionProvider_CUDA(dev == "" ? 0 : int.Parse(dev)); break;
    case "trt": so.AppendExecutionProvider_Tensorrt(dev == "" ? 0 : int.Parse(dev)); break;
    default: Console.WriteLine($"unknown provider '{prov}'"); return 2;
}
using var sess = new InferenceSession(model, so);
Console.WriteLine($"session created in {sw.ElapsedMilliseconds} ms");
var inMeta = sess.InputMetadata["input"];
var dims = inMeta.Dimensions; int h = dims[2], w = dims[3];
var rnd = new Random(1);
var data = new float[3 * h * w];
if (args.Length > 5) data = ReadNpy(args[4]); else for (int i = 0; i < data.Length; i++) data[i] = (float)rnd.NextDouble();
var tensor = new DenseTensor<float>(data, new[] { 1, 3, h, w });
var inputs = new[] { NamedOnnxValue.CreateFromTensor("input", tensor) };
sw.Restart();
using (var r = sess.Run(inputs))
{
    Console.WriteLine($"first run {sw.ElapsedMilliseconds} ms");
    if (args.Length > 5)
    {
        var refOut = ReadNpy(args[5]); var got = r.First().AsTensor<float>().ToArray();
        double mse = 0, max = 0; for (int i = 0; i < got.Length; i++) { double d = got[i] - refOut[i]; mse += d * d; max = Math.Max(max, Math.Abs(d)); }
        mse /= got.Length; Console.WriteLine($"vs torch fp32: PSNR {10 * Math.Log10(1 / mse):F1} dB, max diff {max:F4} (x255 = {max * 255:F1})");
    }
}
var times = new List<double>();
for (int i = 0; i < iters; i++)
{
    sw.Restart(); using var r = sess.Run(inputs); times.Add(sw.Elapsed.TotalMilliseconds);
}
times.Sort();
double mp = h * w / 1e6;
Console.WriteLine($"{prov} {dev} {w}x{h}: median {times[times.Count / 2]:F1} ms, min {times[0]:F1}, max {times[^1]:F1}  => {times[times.Count / 2] / mp:F0} ms/MP input");

return 0;

static float[] ReadNpy(string p)
{
    var b = File.ReadAllBytes(p); int hl = b[8] | (b[9] << 8); int off = 10 + hl;
    var f = new float[(b.Length - off) / 4]; Buffer.BlockCopy(b, off, f, 0, f.Length * 4); return f;
}

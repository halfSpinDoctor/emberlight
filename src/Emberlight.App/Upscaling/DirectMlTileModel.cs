using System.IO;
using System.Text.RegularExpressions;
using Emberlight.Core;
using Microsoft.ML.OnnxRuntime;

namespace Emberlight.App.Upscaling;

/// <summary>
/// Real-ESRGAN x2plus (fp16 weights, fp32 input and output) through ONNX Runtime's DirectML provider, so any DirectX 12 GPU can run it
/// (about 22 ms per 256 px window on an RTX 3080; tools/upscale-bench has the measurements). One model file per window shape,
/// <c>RealESRGANx2-fp16-256x256.onnx</c> and so on, made by tools/upscale-bench/py/export.py; they are looked for in
/// <see cref="ModelsFolders"/>, and a shape whose file is missing is simply not used. Sessions are created when first needed
/// (about 1.5 s each). The model's input is called "input" and its output "output", planar RGB floats in 0..1.
/// </summary>
public sealed class DirectMlTileModel : ITileModel, IDisposable
{
    private static readonly Regex NamePattern = new(@"^RealESRGANx2-fp16-(\d+)x(\d+)\.onnx$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Where model files are looked for, in order: a Models folder beside the exe, then the user's settings folder.</summary>
    public static IReadOnlyList<string> ModelsFolders { get; } = new[]
    {
        Path.Combine(AppContext.BaseDirectory, "Models"),
        Path.Combine(Path.GetDirectoryName(SettingsStore.DefaultPath)!, "Models"),
    };

    private readonly Dictionary<(int, int), string> _files;
    private readonly Dictionary<(int, int), InferenceSession> _sessions = new();
    private readonly int _deviceId;

    /// <summary>The model files found in <see cref="ModelsFolders"/>, by window shape (an earlier folder wins). Touches no GPU.</summary>
    private static Dictionary<(int, int), string> FindFiles()
    {
        var files = new Dictionary<(int, int), string>();
        foreach (string folder in ModelsFolders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (string file in Directory.EnumerateFiles(folder, "RealESRGANx2-fp16-*.onnx"))
            {
                var m = NamePattern.Match(Path.GetFileName(file));
                if (m.Success && int.TryParse(m.Groups[1].Value, out int w) && int.TryParse(m.Groups[2].Value, out int h) && w > 0 && h > 0)
                    files.TryAdd((w, h), file);
            }
        }
        return files;
    }

    private static List<(int Width, int Height)> OrderShapes(IEnumerable<(int, int)> keys) =>
        keys.Select(k => (k.Item1, k.Item2)).OrderBy(s => s.Item1 * s.Item2).ThenBy(s => s.Item1).ToList();

    /// <summary>The window shapes that have a model file installed, smallest first. Cheap: no session is created.</summary>
    public static IReadOnlyList<(int Width, int Height)> InstalledShapes() => OrderShapes(FindFiles().Keys);

    public DirectMlTileModel(int deviceId = 0)
    {
        _deviceId = deviceId;
        _files = FindFiles();
        Shapes = OrderShapes(_files.Keys);
    }

    public IReadOnlyList<(int Width, int Height)> Shapes { get; }

    /// <summary>Milliseconds the last session creation took (0 if none yet).</summary>
    public double LastLoadMs { get; private set; }

    private InferenceSession GetSession(int width, int height)
    {
        if (_sessions.TryGetValue((width, height), out var s)) return s;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        options.AppendExecutionProvider_DML(_deviceId);
        options.EnableMemoryPattern = false;                    // required by the DirectML provider
        options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;   // likewise
        s = new InferenceSession(_files[(width, height)], options);
        LastLoadMs = sw.Elapsed.TotalMilliseconds;
        return _sessions[(width, height)] = s;
    }

    public void Run(int width, int height, float[] input, float[] output)
    {
        var session = GetSession(width, height);
        using var inValue = OrtValue.CreateTensorValueFromMemory(input, new long[] { 1, 3, height, width });
        using var runOptions = new RunOptions();
        using var results = session.Run(runOptions, new[] { "input" }, new[] { inValue }, new[] { "output" });
        results[0].GetTensorDataAsSpan<float>().CopyTo(output);
    }

    public void Dispose()
    {
        foreach (var s in _sessions.Values) s.Dispose();
        _sessions.Clear();
    }
}

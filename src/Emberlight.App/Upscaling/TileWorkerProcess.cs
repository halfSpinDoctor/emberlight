using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Emberlight.Core;

namespace Emberlight.App.Upscaling;

/// <summary>
/// Why the network runs in a second process: with WPF drawing on the GPU in the same process, ONNX Runtime's DirectML runs crash
/// (an access violation inside the D3D12 runtime / NVIDIA driver after a few seconds of back-to-back runs, reproduced with a plain
/// animating WPF window and the model, and gone with WPF's software rendering or with the model in its own process; measured on an
/// RTX 3080, driver 621.24, Windows 10). A separate process avoids it, and also means a driver fault can only kill the worker,
/// which is started again for the next picture.
///
/// The worker is this same exe started with <see cref="WorkerArgument"/> (see <c>Program</c>). The protocol on its stdin/stdout is
/// binary and one request at a time: the parent sends int32 width, int32 height and width*height*3 floats (planar RGB, as the model wants);
/// the worker answers int32 status (0 = ok) followed by 2w*2h*3 floats, or, when the status is 1, int32 length and a UTF-8 message.
/// A closed stdin (the parent has gone) ends the worker.
/// </summary>
public static class TileWorkerProcess
{
    public const string WorkerArgument = "--upscale-worker";

    /// <summary>The worker's side: serves requests until stdin closes. Returns the process exit code.</summary>
    public static int RunWorker()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        using var model = new DirectMlTileModel();
        var inBuffers = new Dictionary<(int, int), float[]>();
        var outBuffers = new Dictionary<(int, int), float[]>();
        var header = new byte[8];
        while (true)
        {
            if (!TryReadExactly(input, header)) return 0;
            int w = BitConverter.ToInt32(header, 0), h = BitConverter.ToInt32(header, 4);
            if (w <= 0 || h <= 0 || w > 4096 || h > 4096) return 2;
            if (!inBuffers.TryGetValue((w, h), out var inBuf))
            {
                inBuffers[(w, h)] = inBuf = new float[3 * w * h];
                outBuffers[(w, h)] = new float[3 * (2 * w) * (2 * h)];
            }
            var outBuf = outBuffers[(w, h)];
            if (!TryReadExactly(input, MemoryMarshal.AsBytes(inBuf.AsSpan()))) return 0;
            try
            {
                model.Run(w, h, inBuf, outBuf);
                output.Write(BitConverter.GetBytes(0));
                output.Write(MemoryMarshal.AsBytes(outBuf.AsSpan()));
            }
            catch (Exception ex)
            {
                byte[] msg = Encoding.UTF8.GetBytes(ex.Message);
                output.Write(BitConverter.GetBytes(1));
                output.Write(BitConverter.GetBytes(msg.Length));
                output.Write(msg);
            }
            output.Flush();
        }
    }

    private static bool TryReadExactly(Stream s, Span<byte> buffer)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = s.Read(buffer[got..]);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }

    /// <summary>The app's side: an <see cref="ITileModel"/> that runs each window in the worker process (started on first use, and again
    /// after it died). Not thread-safe: <see cref="UpscaleService"/> calls it under its run lock.</summary>
    public sealed class Client : ITileModel, IDisposable
    {
        private Process? _process;

        public Client() { Shapes = DirectMlTileModel.InstalledShapes(); }

        public IReadOnlyList<(int Width, int Height)> Shapes { get; }

        /// <summary>Times the worker had to be started (1 normally; more means it crashed and was restarted).</summary>
        public int Starts { get; private set; }

        public void Run(int width, int height, float[] input, float[] output)
        {
            var p = EnsureStarted();
            try
            {
                var stdin = p.StandardInput.BaseStream;
                stdin.Write(BitConverter.GetBytes(width));
                stdin.Write(BitConverter.GetBytes(height));
                stdin.Write(MemoryMarshal.AsBytes(input.AsSpan()));
                stdin.Flush();

                var stdout = p.StandardOutput.BaseStream;
                var status = new byte[4];
                stdout.ReadExactly(status);
                if (BitConverter.ToInt32(status) == 0)
                {
                    stdout.ReadExactly(MemoryMarshal.AsBytes(output.AsSpan()));
                    return;
                }
                var len = new byte[4];
                stdout.ReadExactly(len);
                var msg = new byte[BitConverter.ToInt32(len)];
                stdout.ReadExactly(msg);
                throw new InvalidOperationException(Encoding.UTF8.GetString(msg));   // the model reported an error; the worker is still fine
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException)
            {
                string code = "";
                try { if (p.WaitForExit(2000)) code = $" (exit code 0x{p.ExitCode:X})"; } catch { }
                Kill();
                throw new InvalidOperationException("the upscaling process stopped" + code, ex);
            }
        }

        private Process EnsureStarted()
        {
            if (_process is { HasExited: false } alive) return alive;
            Kill();
            var info = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("no process path"), WorkerArgument)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            var p = Process.Start(info) ?? throw new InvalidOperationException("could not start the upscaling process");
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // keeps the UI smooth, as the worker thread used to
            Starts++;
            return _process = p;
        }

        private void Kill()
        {
            var p = _process;
            _process = null;
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(true); } catch { }
            p.Dispose();
        }

        public void Dispose() => Kill();
    }
}

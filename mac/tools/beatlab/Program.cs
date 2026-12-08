using System.Diagnostics;
using System.Globalization;
using Emberlight.Core;

namespace BeatLab;

/// <summary>
/// Runs an audio file through the app's beat tracker (the same source files, compiled here) and prints the tempo,
/// confidence and lock over time, so tuning can be judged against real music instead of synthetic clicks.
/// Anything macOS can decode works (it goes through <c>afconvert</c>); a mono or stereo 16-bit WAV is read directly.
/// </summary>
internal static class Program
{
    private const string Usage = """
        beatlab - run an audio file through Emberlight's beat tracker

        usage: dotnet run --project mac/tools/beatlab -c Release -- <audio file> [options]

          --from <s>        start this many seconds in            (default 0)
          --to <s>          stop at this many seconds             (default end)
          --every <s>       print a line every N seconds          (default 15)
          --verbose         print every second (same as --every 1)
          --expect <bpm>    the tempo you believe is right: the summary then says how often the tracker agrees
                            (within 3 BPM, counting half and double as right), and --bands uses it
          --bands           also print each band's autocorrelation at 0.5, 1, 1.5, 2, 3 and 4 beats of --expect
                            for the 15 s before each printed line (which band carries the beat?)
          --halve <bpm>     halve tempos above this               (default 120, as in the app)
          --window <s>      tempo averaging window                (default 15)
          --lock <c>        lock confidence                       (default 0.10)
          --release <c>     release confidence                    (default 0.05)
          --lead-ms <ms>    slide timing offset                   (default 0)
          --beats <file>    write the beats the tracker predicted (the moments slides would advance on) to this JSON
                            file, for tools/pycompare to score. Use --halve 1000 to get every beat, not every second one.
        """;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        string path = args[0];
        double from = 0, to = double.MaxValue, every = 15, expect = 0, halve = 120, window = 15, lockAt = 0.10, release = 0.05, leadMs = 0;
        bool bands = false;
        string? beatsFile = null;
        try
        {
            for (int i = 1; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
                double Num() => double.Parse(Next(), CultureInfo.InvariantCulture);
                switch (args[i])
                {
                    case "--from": from = Num(); break;
                    case "--to": to = Num(); break;
                    case "--every": every = Num(); break;
                    case "--verbose": every = 1; break;
                    case "--expect": expect = Num(); break;
                    case "--bands": bands = true; break;
                    case "--halve": halve = Num(); break;
                    case "--window": window = Num(); break;
                    case "--lock": lockAt = Num(); break;
                    case "--release": release = Num(); break;
                    case "--lead-ms": leadMs = Num(); break;
                    case "--beats": beatsFile = Next(); break;
                    default: throw new ArgumentException($"unknown option {args[i]}");
                }
            }
            if (bands && expect <= 0) throw new ArgumentException("--bands needs --expect <bpm>");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(ex.Message + "\n\n" + Usage);
            return 2;
        }

        float[] samples;
        int rate;
        try { (samples, rate) = Audio.Load(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            Console.Error.WriteLine("Could not read the audio: " + ex.Message);
            return 1;
        }

        int start = (int)Math.Min(samples.Length, from * rate), end = (int)Math.Min(samples.Length, to * rate);
        Console.WriteLine($"{Path.GetFileName(path)}: {samples.Length / (double)rate:0.0} s at {rate} Hz; analysing {start / (double)rate:0.#}-{end / (double)rate:0.#} s");
        Console.WriteLine($"options: halve above {halve:0.#} BPM, window {window:0.#} s, lock {lockAt:0.##} / release {release:0.##}, lead {leadMs:0.#} ms\n");

        var options = new BeatOptions(halve, window, leadMs / 1000, lockAt, release);
        var analyzer = new BeatAnalyzer(rate, options);
        var rows = new List<Row>();
        var bandHistory = new BandHistory(rate);
        var envelopeForBands = bands ? new OnsetEnvelope(rate) : null;
        if (envelopeForBands != null) envelopeForBands.Frame += (_, _, _, flux) => bandHistory.Add(flux);

        int advances = 0;
        var beatTimes = new List<double>();
        analyzer.AdvanceDue += a => { advances++; beatTimes.Add(a.BeatTime + start / (double)rate); };
        double nextReport = start / (double)rate + every;
        const int block = 1024;
        for (int i = start; i < end; i += block)
        {
            var chunk = samples.AsSpan(i, Math.Min(block, end - i));
            analyzer.Process(chunk);
            envelopeForBands?.Process(chunk);
            double now = (i + chunk.Length) / (double)rate;
            if (now < nextReport) continue;
            nextReport += every;
            var d = analyzer.Diagnostics();
            var row = new Row(now, d.Bpm, d.Confidence, d.PhaseConfidence, d.Locked,
                string.Join("  ", d.Candidates.Select(c => $"{c.Bpm:0}({c.Score:0.00})")));
            rows.Add(row);
            Console.WriteLine($"{now,7:0.0}s  {(d.Bpm > 0 ? $"{d.Bpm,6:0.0}" : "     -")} BPM  conf {d.Confidence:0.00}  phase {d.PhaseConfidence:0.00}  {(d.Locked ? "LOCK" : "    ")}  {row.Candidates}");
            if (bands && expect > 0) bandHistory.Print(expect, window);
        }

        Summarize(rows, expect, start / (double)rate + window, advances);
        if (beatsFile != null)
        {
            // Beat times in the track's own time (the analyser counts from --from). Only beats it advanced on: none while unlocked.
            File.WriteAllText(beatsFile, "{\"ours\": {\"beats\": [" + string.Join(", ", beatTimes.Select(t => t.ToString("0.000", CultureInfo.InvariantCulture))) + "]}}");
            Console.WriteLine($"  {beatTimes.Count} beats written to {beatsFile}" + (halve < 1000 ? $"  (tempos above {halve:0} BPM are halved; use --halve 1000 for every beat)" : ""));
        }
        return 0;
    }

    private static void Summarize(List<Row> rows, double expect, double settledAfter, int advances)
    {
        // Ignore the first window: the tracker has nothing to go on yet.
        var settled = rows.Where(r => r.Time >= settledAfter && r.Bpm > 0).ToList();
        Console.WriteLine();
        if (settled.Count == 0) { Console.WriteLine("SUMMARY: nothing to summarise (too short, or no tempo found)."); return; }

        var confs = settled.Select(r => r.Confidence).OrderBy(c => c).ToArray();
        double P(double q) => confs[(int)Math.Min(confs.Length - 1, q * confs.Length)];
        Console.WriteLine($"SUMMARY ({settled.Count} lines after the first window):");
        Console.WriteLine($"  confidence   p10 {P(0.1):0.00}   median {P(0.5):0.00}   p90 {P(0.9):0.00}   max {confs[^1]:0.00}");
        Console.WriteLine($"  locked       {100.0 * settled.Count(r => r.Locked) / settled.Count:0}% of lines   (phase confidence mean {settled.Average(r => r.Phase):0.00}, slide advances {advances})");
        var modal = settled.GroupBy(r => Math.Round(r.Bpm)).OrderByDescending(g => g.Count()).First();
        Console.WriteLine($"  tempo        most common {modal.Key:0} BPM ({100.0 * modal.Count() / settled.Count:0}% of lines)");
        if (expect > 0)
        {
            bool Agrees(double bpm) => new[] { 1.0, 0.5, 2.0 }.Any(f => Math.Abs(bpm - expect * f) <= 3 * f);
            double ok = 100.0 * settled.Count(r => Agrees(r.Bpm)) / settled.Count;
            Console.WriteLine($"  vs {expect:0.#} BPM  agrees on {ok:0}% of lines (within 3 BPM; half and double count)");
        }
    }

    private sealed record Row(double Time, double Bpm, double Confidence, double Phase, bool Locked, string Candidates);

    /// <summary>The per-band fluxes of the recent past, for the --bands table.</summary>
    private sealed class BandHistory
    {
        private readonly List<float[]> _frames = new();
        private readonly double _hop;
        private static readonly string[] Names = { "30-120", "120-300", "300-800", "800-2k", "2k-5k", "5k-12k" };
        private static readonly double[] Beats = { 0.5, 1, 1.5, 2, 3, 4 };

        public BandHistory(int sampleRate) => _hop = (double)OnsetEnvelope.Hop / sampleRate;

        public void Add(float[] flux) => _frames.Add((float[])flux.Clone());

        public void Print(double bpm, double windowSeconds)
        {
            int n = Math.Min(_frames.Count, (int)(windowSeconds / _hop));
            if (n < 100) return;
            double beat = 60 / bpm;
            Console.WriteLine($"          autocorrelation by band at {string.Join(" ", Beats.Select(b => $"{b,5}"))} beats");
            for (int band = 0; band < Names.Length; band++)
            {
                var x = Enumerable.Range(_frames.Count - n, n).Select(i => (double)_frames[i][band]).ToArray();
                double mean = x.Average();
                for (int i = 0; i < n; i++) x[i] -= mean;
                double variance = x.Sum(v => v * v) / n + 1e-12;
                string cells = string.Join(" ", Beats.Select(b =>
                {
                    int lag = (int)Math.Round(b * beat / _hop);
                    if (lag <= 0 || lag >= n) return "    -";
                    double s = 0;
                    for (int i = lag; i < n; i++) s += x[i] * x[i - lag];
                    return $"{s / (n - lag) / variance,5:0.00}";
                }));
                Console.WriteLine($"          {Names[band],-8}                       {cells}");
            }
        }
    }
}

/// <summary>Reads audio as mono float samples: WAV directly, anything else through macOS's <c>afconvert</c>.</summary>
internal static class Audio
{
    public static (float[] Samples, int Rate) Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"no such file: {path}");
        if (string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase)) return ReadWav(File.ReadAllBytes(path));

        string temp = Path.Combine(Path.GetTempPath(), $"beatlab-{Guid.NewGuid():N}.wav");
        try
        {
            Console.WriteLine("converting with afconvert...");
            var psi = new ProcessStartInfo("afconvert") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-f", "WAVE", "-d", "LEI16", "-c", "1", path, temp }) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("could not start afconvert");
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"afconvert failed ({process.ExitCode}): {error.Trim()}");
            return ReadWav(File.ReadAllBytes(temp));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("afconvert (macOS) was not found; convert the file to a 16-bit WAV first");
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private static (float[] Samples, int Rate) ReadWav(byte[] bytes)
    {
        if (bytes.Length < 44 || bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F') throw new InvalidDataException("not a WAV file");
        int pos = 12, rate = 0, channels = 1, bits = 16, dataStart = -1, dataLength = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int length = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(bytes, pos + 10);
                rate = BitConverter.ToInt32(bytes, pos + 12);
                bits = BitConverter.ToInt16(bytes, pos + 22);
            }
            else if (id == "data") { dataStart = pos + 8; dataLength = Math.Min(length < 0 ? int.MaxValue : length, bytes.Length - dataStart); break; }
            pos += 8 + length + (length & 1);
        }
        if (dataStart < 0 || rate <= 0) throw new InvalidDataException("the WAV has no audio data");
        if (bits != 16) throw new InvalidDataException($"only 16-bit WAV is supported (this one is {bits}-bit)");
        int frames = dataLength / (2 * channels);
        var samples = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++) sum += BitConverter.ToInt16(bytes, dataStart + 2 * (i * channels + c)) / 32768f;
            samples[i] = sum / channels;
        }
        return (samples, rate);
    }
}

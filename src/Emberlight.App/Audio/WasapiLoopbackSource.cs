using System.Diagnostics;
using System.Runtime.InteropServices;
using Emberlight.Core;

namespace Emberlight.App;

/// <summary>
/// Listens to everything the PC is playing: WASAPI loopback capture of the default output device (shared mode, so
/// nothing about playback changes). Written against the Windows COM interfaces directly (no NuGet, no bundled
/// native code); the declarations are in <see cref="Wasapi"/>.
///
/// A capture thread polls every 10 ms. Loopback delivers nothing while the device is silent, so the gap is filled
/// with zeros to keep the stream contiguous (the beat tracker counts time in samples). If the default output device
/// changes, or the device is removed, capture reopens on the new default; the stream is resampled to the rate it
/// started with, so <see cref="SampleRate"/> never changes.
/// </summary>
public sealed class WasapiLoopbackSource : ISystemAudioSource
{
    private const int PollMilliseconds = 10;
    private const int DeviceCheckMilliseconds = 1000;
    private const int MaxSilenceBlockMilliseconds = 100;

    private Thread? _thread;
    private volatile bool _stop;
    private readonly ManualResetEventSlim _started = new();
    private Exception? _startError;

    public int SampleRate { get; private set; }

    public event Action<float[]>? SamplesAvailable;

    public void Start()
    {
        if (_thread != null) throw new InvalidOperationException("Already started.");
        _thread = new Thread(Run) { IsBackground = true, Name = "Emberlight loopback capture" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        _started.Wait();
        if (_startError != null)
        {
            Dispose();
            throw _startError as InvalidOperationException ?? new InvalidOperationException(_startError.Message, _startError);
        }
    }

    private void Run()
    {
        Capture? capture = null;
        try
        {
            capture = Capture.Open();
            SampleRate = capture.SampleRate;
        }
        catch (Exception ex)
        {
            _startError = ex;
            _started.Set();
            return;
        }
        _started.Set();

        StreamResampler? resampler = capture.SampleRate == SampleRate ? null : new StreamResampler(capture.SampleRate, SampleRate);
        var clock = Stopwatch.StartNew();
        long lastDeviceCheck = 0, lastData = 0;
        long retryAt = 0;
        try
        {
            while (!_stop)
            {
                Thread.Sleep(PollMilliseconds);
                long now = clock.ElapsedMilliseconds;

                if (capture == null)
                {
                    // Between devices: keep the stream going with silence, and try to reopen.
                    DeliverSilence(now, ref lastData);
                    if (now < retryAt) continue;
                    retryAt = now + DeviceCheckMilliseconds;
                    try { capture = Capture.Open(); resampler = Resampler(capture); lastDeviceCheck = now; lastData = now; }
                    catch (Exception) { capture = null; }
                    continue;
                }

                bool broken = false;
                try
                {
                    bool got = false;
                    while (capture.TryRead(out float[]? mono))
                    {
                        got = true;
                        Deliver(resampler != null ? resampler.Process(mono!) : mono!);
                    }
                    if (got) lastData = now;
                    else DeliverSilence(now, ref lastData);

                    if (now - lastDeviceCheck >= DeviceCheckMilliseconds)
                    {
                        lastDeviceCheck = now;
                        if (capture.DefaultDeviceChanged()) broken = true;
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                    broken = true;      // device invalidated (unplugged, format changed, ...)
                }

                if (broken)
                {
                    capture.Dispose();
                    capture = null;
                    retryAt = now;
                }
            }
        }
        finally
        {
            capture?.Dispose();
        }

        StreamResampler? Resampler(Capture c) => c.SampleRate == SampleRate ? null : new StreamResampler(c.SampleRate, SampleRate);
    }

    /// <summary>Delivers zeros for the time since the last data, in blocks of at most 100 ms.</summary>
    private void DeliverSilence(long now, ref long lastData)
    {
        // Loopback only delivers while something plays. After one poll interval of quiet, start filling.
        double seconds = (now - lastData) / 1000.0;
        if (seconds < PollMilliseconds / 1000.0) return;
        int samples = (int)(seconds * SampleRate);
        lastData = now;
        while (samples > 0)
        {
            int n = Math.Min(samples, SampleRate * MaxSilenceBlockMilliseconds / 1000);
            Deliver(new float[n]);
            samples -= n;
        }
    }

    private void Deliver(float[] block)
    {
        if (block.Length == 0) return;
        try { SamplesAvailable?.Invoke(block); }
        catch { /* a failing listener must not stop capture */ }
    }

    public void Dispose()
    {
        _stop = true;
        var thread = _thread;
        _thread = null;
        if (thread != null && thread != Thread.CurrentThread) thread.Join(2000);
        SamplesAvailable = null;
    }

    /// <summary>One open capture session on one output device.</summary>
    private sealed class Capture : IDisposable
    {
        private Wasapi.IMMDeviceEnumerator? _enumerator;
        private Wasapi.IMMDevice? _device;
        private Wasapi.IAudioClient? _client;
        private Wasapi.IAudioCaptureClient? _reader;
        private IntPtr _format;
        private readonly string _deviceId;
        private readonly int _channels;
        private bool _started;

        public int SampleRate { get; }

        private Capture(Wasapi.IMMDeviceEnumerator enumerator, Wasapi.IMMDevice device, string deviceId,
            Wasapi.IAudioClient client, IntPtr format, int sampleRate, int channels)
        {
            _enumerator = enumerator; _device = device; _deviceId = deviceId; _client = client;
            _format = format; SampleRate = sampleRate; _channels = channels;
        }

        public static Capture Open()
        {
            Wasapi.IMMDeviceEnumerator? enumerator = null;
            Wasapi.IMMDevice? device = null;
            Wasapi.IAudioClient? client = null;
            IntPtr format = IntPtr.Zero;
            try
            {
                enumerator = (Wasapi.IMMDeviceEnumerator)new Wasapi.MMDeviceEnumeratorClass();
                int hr = enumerator.GetDefaultAudioEndpoint(Wasapi.EDataFlow.Render, Wasapi.ERole.Console, out device);
                if (hr != 0 || device == null)
                    throw new InvalidOperationException("No audio output device was found to listen to.");
                device.GetId(out string id);

                Guid iid = Wasapi.IID_IAudioClient;
                hr = device.Activate(ref iid, Wasapi.CLSCTX_ALL, IntPtr.Zero, out object o);
                Wasapi.Check(hr, "open the audio output device");
                client = (Wasapi.IAudioClient)o;

                Wasapi.Check(client.GetMixFormat(out format), "read the audio format");
                var f = Marshal.PtrToStructure<Wasapi.WAVEFORMATEX>(format);
                if (!Wasapi.IsFloat32(format, f))
                    throw new InvalidOperationException("The audio output isn't 32-bit float audio, which beat sync needs.");

                Wasapi.Check(client.Initialize(Wasapi.AUDCLNT_SHAREMODE_SHARED, Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    2_000_000 /* 200 ms in 100 ns units */, 0, format, IntPtr.Zero), "start listening to the audio output");

                Guid captureIid = Wasapi.IID_IAudioCaptureClient;
                Wasapi.Check(client.GetService(ref captureIid, out object r), "attach to the audio output");
                var capture = new Capture(enumerator, device, id, client, format, (int)f.nSamplesPerSec, Math.Max(1, (int)f.nChannels))
                {
                    _reader = (Wasapi.IAudioCaptureClient)r
                };
                Wasapi.Check(client.Start(), "start listening");
                capture._started = true;
                return capture;
            }
            catch
            {
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                Release(client); Release(device); Release(enumerator);
                throw;
            }
        }

        /// <summary>Reads one pending packet as mono; false when nothing is waiting.</summary>
        public bool TryRead(out float[]? mono)
        {
            mono = null;
            var reader = _reader!;
            Wasapi.Check(reader.GetNextPacketSize(out uint frames), "read audio");
            if (frames == 0) return false;
            Wasapi.Check(reader.GetBuffer(out IntPtr data, out uint got, out uint flags, out _, out _), "read audio");
            try
            {
                if ((flags & Wasapi.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || data == IntPtr.Zero)
                {
                    mono = new float[got];
                }
                else
                {
                    var samples = new float[got * _channels];
                    Marshal.Copy(data, samples, 0, samples.Length);
                    mono = AudioConvert.ToMono(samples, _channels);
                }
            }
            finally
            {
                reader.ReleaseBuffer(got);
            }
            return true;
        }

        /// <summary>True when Windows' default output device is no longer the one being captured.</summary>
        public bool DefaultDeviceChanged()
        {
            int hr = _enumerator!.GetDefaultAudioEndpoint(Wasapi.EDataFlow.Render, Wasapi.ERole.Console, out Wasapi.IMMDevice? now);
            if (hr != 0 || now == null) return true;
            try
            {
                now.GetId(out string id);
                return id != _deviceId;
            }
            finally { Release(now); }
        }

        public void Dispose()
        {
            if (_client != null && _started) { try { _client.Stop(); } catch { } }
            if (_format != IntPtr.Zero) { Marshal.FreeCoTaskMem(_format); _format = IntPtr.Zero; }
            Release(_reader); Release(_client); Release(_device); Release(_enumerator);
            _reader = null; _client = null; _device = null; _enumerator = null;
        }

        private static void Release(object? com)
        {
            if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        }
    }
}

/// <summary>The few WASAPI / MMDevice COM declarations loopback capture needs (vtable order matters).</summary>
internal static class Wasapi
{
    public const uint CLSCTX_ALL = 0x17;
    public const int AUDCLNT_SHAREMODE_SHARED = 0;
    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    public enum EDataFlow { Render = 0, Capture = 1, All = 2 }
    public enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    /// <summary>WAVE_FORMAT_IEEE_FLOAT (3), or WAVE_FORMAT_EXTENSIBLE (0xFFFE) whose SubFormat GUID (at offset 24) is float.</summary>
    public static bool IsFloat32(IntPtr format, WAVEFORMATEX f)
    {
        if (f.wBitsPerSample != 32) return false;
        if (f.wFormatTag == 3) return true;
        if (f.wFormatTag != 0xFFFE || f.cbSize < 22) return false;
        byte[] guid = new byte[16];
        Marshal.Copy(format + 24, guid, 0, 16);
        return new Guid(guid) == SubtypeIeeeFloat;
    }

    public static void Check(int hr, string what)
    {
        if (hr != 0) throw new InvalidOperationException($"Could not {what} (Windows audio error 0x{hr:X8}).");
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumeratorClass { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}

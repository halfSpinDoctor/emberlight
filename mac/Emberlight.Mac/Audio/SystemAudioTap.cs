using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Emberlight.Core;
using ObjCRuntime;

namespace Emberlight.Mac;

/// <summary>
/// Listens to everything the Mac is playing, using a Core Audio process tap (macOS 14.2+): a global mono tap
/// ("all processes except none") wrapped in a private aggregate device, read through an IOProc. Needs only the
/// "Audio Recording" permission (<c>NSAudioCaptureUsageDescription</c> in Info.plist), not Screen Recording. If the
/// permission is denied macOS does not fail - it delivers silence - so the beat overlay shows the input level.
///
/// The Microsoft.macOS bindings don't cover this API, so the C functions are called through P/Invoke into the
/// system's CoreAudio framework and the one Objective-C class involved (<c>CATapDescription</c>) through
/// <c>objc_msgSend</c>. Nothing is bundled or compiled natively.
/// </summary>
internal sealed unsafe class SystemAudioTap : ISystemAudioSource
{
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string ObjC = "/usr/lib/libobjc.dylib";

    // ---- Core Audio ----
    [StructLayout(LayoutKind.Sequential)]
    private struct AudioObjectPropertyAddress { public uint Selector, Scope, Element; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioStreamBasicDescription
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    [DllImport(CoreAudio)] private static extern int AudioHardwareCreateProcessTap(IntPtr description, out uint tapId);
    [DllImport(CoreAudio)] private static extern int AudioHardwareDestroyProcessTap(uint tapId);
    [DllImport(CoreAudio)] private static extern int AudioHardwareCreateAggregateDevice(IntPtr description, out uint deviceId);
    [DllImport(CoreAudio)] private static extern int AudioHardwareDestroyAggregateDevice(uint deviceId);
    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyData(uint objectId, ref AudioObjectPropertyAddress address,
        uint qualifierSize, IntPtr qualifier, ref uint dataSize, void* data);
    [DllImport(CoreAudio)] private static extern int AudioDeviceCreateIOProcID(uint device,
        delegate* unmanaged<uint, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, int> proc, IntPtr clientData, out IntPtr procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceDestroyIOProcID(uint device, IntPtr procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceStart(uint device, IntPtr procId);
    [DllImport(CoreAudio)] private static extern int AudioDeviceStop(uint device, IntPtr procId);

    private const uint SystemObject = 1;                       // kAudioObjectSystemObject
    private const uint ScopeGlobal = 0x676C6F62;               // 'glob'
    private const uint DefaultSystemOutputDevice = 0x734F7574; // 'sOut'
    private const uint DeviceUid = 0x75696420;                 // 'uid '
    private const uint TapFormat = 0x74666D74;                 // 'tfmt'
    private const uint FlagIsFloat = 1, FlagIsNonInterleaved = 0x20;

    // ---- Objective-C runtime (for CATapDescription) ----
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr receiver, IntPtr selector, byte arg);

    private uint _tapId, _deviceId;
    private IntPtr _procId, _description;
    private GCHandle _self;
    private bool _started;
    private bool _disposed;
    private int _channels;
    private bool _interleaved;

    /// <summary>Samples per second of what <see cref="SamplesAvailable"/> delivers.</summary>
    public int SampleRate { get; private set; }

    /// <summary>Raised on a Core Audio thread with a freshly allocated mono block; keep the handler quick.</summary>
    public event Action<float[]>? SamplesAvailable;

    /// <summary>Creates the tap and starts listening. Throws <see cref="InvalidOperationException"/> with a readable
    /// message if any step fails (older macOS, permission problems, an audio device in an odd state...).</summary>
    public void Start()
    {
        try
        {
            IntPtr cls = objc_getClass("CATapDescription");
            if (cls == IntPtr.Zero) throw new InvalidOperationException("System audio capture needs macOS 14.2 or later.");

            using var excluded = new NSArray();   // exclude no processes = tap everything
            _description = Send(Send(cls, sel("alloc")), sel("initMonoGlobalTapButExcludeProcesses:"), excluded.Handle);
            if (_description == IntPtr.Zero) throw new InvalidOperationException("Could not describe the audio tap.");
            using var tapName = new NSString("Emberlight beat detection");
            Send(_description, sel("setName:"), tapName.Handle);
            SendBool(_description, sel("setPrivate:"), 1);
            string tapUuid = Runtime.GetNSObject<NSUuid>(Send(_description, sel("UUID")))!.AsString();

            Check(AudioHardwareCreateProcessTap(_description, out _tapId), "create the audio tap");

            string outputUid = DefaultOutputUid();
            string aggregateUid = Guid.NewGuid().ToString();
            using var subTap = NSDictionary.FromObjectsAndKeys(
                new NSObject[] { new NSString(tapUuid), NSNumber.FromBoolean(true) },
                new NSObject[] { new NSString("uid"), new NSString("drift") });
            using var subDevice = NSDictionary.FromObjectsAndKeys(
                new NSObject[] { new NSString(outputUid) }, new NSObject[] { new NSString("uid") });
            using var aggregate = NSDictionary.FromObjectsAndKeys(
                new NSObject[]
                {
                    new NSString("Emberlight beat detection"), new NSString(aggregateUid), new NSString(outputUid),
                    NSNumber.FromBoolean(true), NSNumber.FromBoolean(true),
                    NSArray.FromNSObjects(subDevice), NSArray.FromNSObjects(subTap),
                },
                new NSObject[]
                {
                    new NSString("name"), new NSString("uid"), new NSString("master"),
                    new NSString("private"), new NSString("tapautostart"),
                    new NSString("subdevices"), new NSString("taps"),
                });
            Check(AudioHardwareCreateAggregateDevice(aggregate.Handle, out _deviceId), "create the aggregate audio device");

            ReadFormat();

            _self = GCHandle.Alloc(this);
            Check(AudioDeviceCreateIOProcID(_deviceId, &IoProc, GCHandle.ToIntPtr(_self), out _procId), "attach to the audio device");
            Check(AudioDeviceStart(_deviceId, _procId), "start listening");
            _started = true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Dispose();
            throw new InvalidOperationException("Core Audio isn't available here (macOS 14.2 or later is needed).", ex);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void ReadFormat()
    {
        var address = new AudioObjectPropertyAddress { Selector = TapFormat, Scope = ScopeGlobal, Element = 0 };
        var format = new AudioStreamBasicDescription();
        uint size = (uint)sizeof(AudioStreamBasicDescription);
        Check(AudioObjectGetPropertyData(_tapId, ref address, 0, IntPtr.Zero, ref size, &format), "read the tap's audio format");
        if ((format.FormatFlags & FlagIsFloat) == 0 || format.BitsPerChannel != 32)
            throw new InvalidOperationException("The audio tap isn't 32-bit float audio.");
        SampleRate = (int)format.SampleRate;
        _channels = (int)Math.Max(1, format.ChannelsPerFrame);
        _interleaved = (format.FormatFlags & FlagIsNonInterleaved) == 0;
    }

    private static string DefaultOutputUid()
    {
        var address = new AudioObjectPropertyAddress { Selector = DefaultSystemOutputDevice, Scope = ScopeGlobal, Element = 0 };
        uint device = 0, size = sizeof(uint);
        Check(AudioObjectGetPropertyData(SystemObject, ref address, 0, IntPtr.Zero, ref size, &device), "find the output device");
        address.Selector = DeviceUid;
        IntPtr uid = IntPtr.Zero;
        size = (uint)IntPtr.Size;
        Check(AudioObjectGetPropertyData(device, ref address, 0, IntPtr.Zero, ref size, &uid), "read the output device's id");
        return Runtime.GetNSObject<NSString>(uid)?.ToString() ?? throw new InvalidOperationException("The output device has no id.");
    }

    [UnmanagedCallersOnly]
    private static int IoProc(uint device, IntPtr now, IntPtr inputData, IntPtr inputTime, IntPtr outputData, IntPtr outputTime, IntPtr client)
    {
        try
        {
            if (GCHandle.FromIntPtr(client).Target is SystemAudioTap tap) tap.OnBuffers((byte*)inputData);
        }
        catch
        {
            // Never let an exception cross back into Core Audio.
        }
        return 0;
    }

    /// <summary>Walks an <c>AudioBufferList</c> (uint count, then 8-aligned buffers of {uint channels, uint bytes, void* data})
    /// and hands on one mono block: channels averaged, interleaved or not.</summary>
    private void OnBuffers(byte* list)
    {
        if (list == null) return;
        uint count = *(uint*)list;
        byte* buffers = list + 8;
        if (count == 0) return;

        if (_interleaved)
        {
            uint bytes = *(uint*)(buffers + 4);
            float* data = *(float**)(buffers + 8);
            if (data == null) return;
            int channels = (int)Math.Max(1, *(uint*)buffers);
            int frames = (int)(bytes / sizeof(float)) / channels;
            var mono = new float[frames];
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++) sum += data[f * channels + c];
                mono[f] = sum / channels;
            }
            SamplesAvailable?.Invoke(mono);
        }
        else
        {
            uint bytes = *(uint*)(buffers + 4);
            int frames = (int)(bytes / sizeof(float));
            var mono = new float[frames];
            int used = 0;
            for (uint b = 0; b < count; b++)
            {
                byte* buffer = buffers + 16 * b;
                float* data = *(float**)(buffer + 8);
                if (data == null) continue;
                int n = Math.Min(frames, (int)(*(uint*)(buffer + 4) / sizeof(float)));
                for (int f = 0; f < n; f++) mono[f] += data[f];
                used++;
            }
            if (used > 1) for (int f = 0; f < frames; f++) mono[f] /= used;
            SamplesAvailable?.Invoke(mono);
        }
    }

    private static IntPtr sel(string name) => sel_registerName(name);

    private static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"Could not {what} (Core Audio error {status}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_started) AudioDeviceStop(_deviceId, _procId);
        if (_procId != IntPtr.Zero) AudioDeviceDestroyIOProcID(_deviceId, _procId);
        if (_deviceId != 0) AudioHardwareDestroyAggregateDevice(_deviceId);
        if (_tapId != 0) AudioHardwareDestroyProcessTap(_tapId);
        if (_self.IsAllocated) _self.Free();
        SamplesAvailable = null;
    }
}

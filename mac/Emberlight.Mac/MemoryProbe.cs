using System.Runtime.InteropServices;

namespace Emberlight.Mac;

/// <summary>The process's physical footprint (what Activity Monitor's "Memory" column and the system's memory-pressure
/// kills count, including IOSurfaces and Core ML buffers that RSS can miss), for developer checks such as <c>--upscale-soak</c>.</summary>
internal static class MemoryProbe
{
    private const int TaskVmInfo = 22;              // TASK_VM_INFO
    private const int PhysFootprintOffset = 144;    // offsetof(task_vm_info_data_t, phys_footprint)

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern int task_info(uint task, int flavor, byte[] info, ref uint count);

    private static readonly uint TaskSelf = (uint)ObjCRuntime.Dlfcn.GetInt32(ObjCRuntime.Dlfcn.dlopen("/usr/lib/libSystem.dylib", 0), "mach_task_self_");

    /// <summary>Megabytes, or -1 if the kernel wouldn't say.</summary>
    public static double FootprintMB()
    {
        var buf = new byte[1024];
        uint count = (uint)(buf.Length / 4);
        if (task_info(TaskSelf, TaskVmInfo, buf, ref count) != 0 || count * 4 < PhysFootprintOffset + 8) return -1;
        return BitConverter.ToUInt64(buf, PhysFootprintOffset) / 1048576.0;
    }
}

using System.Runtime.InteropServices;

namespace URUI.Internal.Interop
{
    internal static class LayerCommandKind
    {
        internal const int Push = 1;
        internal const int Pop = 2;
        internal const int SaveMask = 3;
        internal const int Composite = 4;
        internal const int ReleaseMask = 5;
        internal const int ApplyMask = 6;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LayerCommandNative
    {
        internal int command_index;
        internal int kind;
        internal ulong source;
        internal ulong target;
        internal ulong mask;
        internal int blend;
        internal int flags;
        internal int clip_x;
        internal int clip_y;
        internal int clip_w;
        internal int clip_h;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FilterNative
    {
        internal ulong handle;
        internal ulong element;
        internal float value;
        internal float sigma;
        internal float x;
        internal float y;
        internal float r;
        internal float g;
        internal float b;
        internal float a;
    }

    internal static partial class NativeMethods
    {
        [DllImport(NativeLibrary.Name, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int urui_filter_api_version();

        [DllImport(NativeLibrary.Name, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int urui_filter_info(ulong surface, ulong handle, out FilterNative value, [Out] byte[] name, int capacity, out int required);

        [DllImport(NativeLibrary.Name, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int urui_get_layer_commands(ulong surface, [Out] LayerCommandNative[] commands, int capacity);
    }
}

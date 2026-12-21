using System.Runtime.InteropServices;

namespace DualPlay.InputRouter.Interop;

internal static class InterceptionNative
{
    public const string DllName = "interception.dll";

    public const ushort INTERCEPTION_FILTER_KEY_ALL = 0xFFFF;
    public const ushort INTERCEPTION_FILTER_MOUSE_ALL = 0xFFFF;

    public const ushort SCANCODE_CTRL = 0x1D;
    public const ushort SCANCODE_ALT = 0x38;
    public const ushort SCANCODE_BACKSPACE = 0x0E;
    public const ushort KEY_UP_FLAG = 0x01;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int PredicateDelegate(int device);

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyStroke
    {
        public ushort Code;
        public ushort State;
        public uint Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseStroke
    {
        public ushort State;
        public ushort Flags;
        public short Rolling;
        public int X;
        public int Y;
        public uint Information;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr interception_create_context();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void interception_destroy_context(IntPtr context);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void interception_set_filter(IntPtr context, PredicateDelegate predicate, ushort filter);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_wait_with_timeout(IntPtr context, uint milliseconds);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_receive(IntPtr context, int device, IntPtr stroke, uint nstroke);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_send(IntPtr context, int device, IntPtr stroke, uint nstroke);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint interception_get_hardware_id(IntPtr context, int device, IntPtr hardwareIdBuffer, uint bufferSize);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_is_keyboard(int device);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_is_mouse(int device);
}

using System;
using System.Runtime.InteropServices;

namespace CopyManager;

internal static class Native
{
    internal const int HotkeyMessage = 0x0312;
    internal const int ClipboardMessage = 0x031D;
    internal const int HotkeyId = 1;
    private const ushort Control = 0x11;
    private const ushort V = 0x56;
    private const uint KeyUp = 2;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AddClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    internal static extern bool RemoveClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int inputSize);

    internal static bool ModifiersDown() =>
        (GetAsyncKeyState(Control) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x10) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x12) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x5B) & 0x8000) != 0 ||
        (GetAsyncKeyState(0x5C) & 0x8000) != 0;

    internal static bool SendPaste()
    {
        Input[] keys = [Key(Control), Key(V), Key(V, KeyUp), Key(Control, KeyUp)];
        var sent = SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>());
        if (sent > 0 && sent < keys.Length)
            SendInput(2, [Key(V, KeyUp), Key(Control, KeyUp)], Marshal.SizeOf<Input>());
        return sent == keys.Length;
    }

    private static Input Key(ushort key, uint flags = 0) =>
        new() { Type = 1, Data = new() { Keyboard = new() { Key = key, Flags = flags } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }
}

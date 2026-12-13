using System;
using System.Runtime.InteropServices;

namespace CopyManager;

internal static class Native
{
    internal const int HotkeyMessage = 0x0312;
    internal const int ClipboardMessage = 0x031D;
    internal const int MouseActivateMessage = 0x0021;
    internal const int MouseDoNotActivate = 3;
    internal const int HotkeyId = 1;
    internal const uint NoRepeat = 0x4000;
    internal const uint ModShift = 0x0004;
    internal const uint ModControl = 0x0002;
    private const uint ForegroundEvent = 3;
    private const int ExtendedStyleIndex = -20;
    private const int NoActivateStyle = 0x08000000;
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int style);

    internal static void SetPassiveWindow(nint window, bool passive)
    {
        var style = GetWindowLong(window, ExtendedStyleIndex);
        SetWindowLong(window, ExtendedStyleIndex, passive ? style | NoActivateStyle : style & ~NoActivateStyle);
    }

    internal delegate void WinEventCallback(nint hook, uint type, nint window, int objectId, int childId, uint threadId, uint time);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventCallback callback,
        uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    internal static nint WatchForeground(WinEventCallback callback) =>
        SetWinEventHook(ForegroundEvent, ForegroundEvent, 0, callback, 0, 0, 0);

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

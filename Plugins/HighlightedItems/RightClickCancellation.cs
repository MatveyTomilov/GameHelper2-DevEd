using System.Runtime.InteropServices;

namespace HighlightedItems;

// Windows delivers low-level mouse events to the installing thread's message loop,
// including clicks on the game while the overlay is waiting between slots.
internal sealed class RightClickCancellation
{
    private const int LowLevelMouseHook = 14;
    private const int RightButtonDown = 0x0204;
    private readonly HookProc callback;
    private nint hook;
    internal bool Requested { get; private set; }

    internal RightClickCancellation() => callback = OnMouse;

    internal bool Start()
    {
        Requested = false;
        hook = SetWindowsHookExW(LowLevelMouseHook, callback, GetModuleHandleW(null), 0);
        return hook != 0;
    }

    internal void Stop()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
        Requested = false;
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && message == RightButtonDown) Requested = true;
        return CallNextHookEx(0, code, message, data);
    }

    private delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern nint GetModuleHandleW(string? module);
}

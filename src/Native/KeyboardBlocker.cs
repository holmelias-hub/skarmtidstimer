using System.Runtime.InteropServices;
using static Skarmtidstimer.Native.NativeMethods;

namespace Skarmtidstimer.Native;

/// <summary>
/// Low-level keyboard hook (WH_KEYBOARD_LL) som bara är aktiv medan slutrutan visas.
/// Blockerar Alt+Tab, Alt+F4, Alt+Esc, Alt+Mellanslag, Windows-tangenterna,
/// Ctrl+Esc och Ctrl+Shift+Esc.
///
/// Hooken släpps alltid: när slutrutan stängs, vid ohanterade undantag och vid
/// processavslut. Kraschar processen helt tar Windows själv bort hooken,
/// eftersom en hook aldrig överlever processen som installerade den.
/// </summary>
internal static class KeyboardBlocker
{
    private static IntPtr _hook = IntPtr.Zero;
    // Delegaten måste hållas vid liv, annars kan GC samla in den medan Windows anropar den.
    private static readonly LowLevelKeyboardProc Proc = HookCallback;

    public static bool IsActive => _hook != IntPtr.Zero;

    public static void Enable()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Core.Log.Write($"Kunde inte installera tangentbordshook, fel {Marshal.GetLastWin32Error()}");
        else
            Core.Log.Write("Tangentbordshook aktiv.");
    }

    public static void Disable()
    {
        var h = Interlocked.Exchange(ref _hook, IntPtr.Zero);
        if (h != IntPtr.Zero)
        {
            UnhookWindowsHookEx(h);
            Core.Log.Write("Tangentbordshook släppt.");
        }
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (ShouldBlock(k)) return (IntPtr)1;
            }
        }
        catch
        {
            // Ett fel här får aldrig låsa tangentbordet – släpp igenom.
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool ShouldBlock(KBDLLHOOKSTRUCT k)
    {
        bool alt = (k.flags & LLKHF_ALTDOWN) != 0;
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

        return (int)k.vkCode switch
        {
            VK_LWIN or VK_RWIN => true,          // Windows-tangenten (och Win+D, Win+Tab m.fl.)
            VK_TAB => alt,                       // Alt+Tab
            VK_F4 => alt,                        // Alt+F4
            VK_ESCAPE => alt || ctrl,            // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
            VK_SPACE => alt,                     // Alt+Mellanslag (fönstermeny)
            _ => false,
        };
    }
}

using System;
using System.Runtime.InteropServices;

namespace WinClipboard;
internal static class Native
{
    internal const int WM_CLIPBOARDUPDATE=0x031D, WM_HOTKEY=0x0312;
    internal const int WM_MOUSEACTIVATE=0x21, MA_NOACTIVATE=3, WH_MOUSE_LL=14;
    internal const int VK_LBUTTON=1, VK_UP=0x26, VK_DOWN=0x28, VK_RETURN=0x0D, VK_ESCAPE=0x1B, VK_DELETE=0x2E;
    internal const int WH_KEYBOARD_LL=13, WM_KEYDOWN=0x100, WM_KEYUP=0x101, WM_SYSKEYDOWN=0x104, WM_SYSKEYUP=0x105;
    internal const int VK_LWIN=0x5B, VK_RWIN=0x5C, VK_V=0x56, VK_CONTROL=0x11, VK_SHIFT=0x10, VK_MENU=0x12;
    internal const uint MOD_ALT=1, MOD_CONTROL=2, MOD_NOREPEAT=0x4000;
    internal const uint SWP_NOSIZE=1, SWP_NOZORDER=4, SWP_NOACTIVATE=0x10;
    internal delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] internal struct KeyboardHook { public uint vkCode, scanCode, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseHook { public POINT point; public uint mouseData, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct GUITHREADINFO { public uint cbSize,flags; public IntPtr hwndActive,hwndFocus,hwndCapture,hwndMenuOwner,hwndMoveSize,hwndCaret; public RECT rcCaret; }
    [StructLayout(LayoutKind.Sequential)] internal struct KEYBDINPUT { public ushort wVk,wScan; public uint dwFlags,time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] internal struct MOUSEINPUT { public int dx,dy; public uint mouseData,dwFlags,time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] internal struct InputUnion { [FieldOffset(0)] public KEYBDINPUT keyboard; [FieldOffset(0)] public MOUSEINPUT mouse; }
    [StructLayout(LayoutKind.Sequential)] internal struct INPUT { public uint type; public InputUnion data; }
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint vk);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll",EntryPoint="SetWindowsHookExW",SetLastError=true)] internal static extern IntPtr SetWindowsHookEx(int id,HookProc proc,IntPtr module,uint threadId);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr wParam,IntPtr lParam);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool GetGUIThreadInfo(uint id,ref GUITHREADINFO info);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool ClientToScreen(IntPtr hwnd,ref POINT pt);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(IntPtr hwnd,out RECT rect);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll",SetLastError=true)] internal static extern uint SendInput(uint count,INPUT[] inputs,int size);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW",SetLastError=true)] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(POINT pt);
    internal static void SetNoActivate(IntPtr hwnd,bool enabled)
    {
        const int GWL_EXSTYLE=-20, WS_EX_NOACTIVATE=0x08000000;
        int style=GetWindowLong(hwnd,GWL_EXSTYLE);
        int next=enabled?style|WS_EX_NOACTIVATE:style&~WS_EX_NOACTIVATE;
        if(next!=style)SetWindowLong(hwnd,GWL_EXSTYLE,next);
    }
    internal static bool IsOwnWindow(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero)return false;
        GetWindowThreadProcessId(hwnd,out uint pid);return pid==(uint)Environment.ProcessId;
    }
    internal static IntPtr FocusedChild(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero)return IntPtr.Zero;
        var info=new GUITHREADINFO{cbSize=(uint)Marshal.SizeOf<GUITHREADINFO>()};
        return GetGUIThreadInfo(GetWindowThreadProcessId(hwnd,out _),ref info)?info.hwndFocus:IntPtr.Zero;
    }
    internal static bool Down(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    internal static POINT Anchor(IntPtr foreground)
    {
        if(foreground!=IntPtr.Zero) {
            uint thread=GetWindowThreadProcessId(foreground,out _);
            var info=new GUITHREADINFO{cbSize=(uint)Marshal.SizeOf<GUITHREADINFO>()};
            if(GetGUIThreadInfo(thread,ref info)&&info.hwndCaret!=IntPtr.Zero) {
                var point=new POINT{X=info.rcCaret.Left,Y=info.rcCaret.Bottom+4};
                if(ClientToScreen(info.hwndCaret,ref point)) return point;
            }
        }
        GetCursorPos(out var cursor); return cursor;
    }
    private static INPUT Key(ushort vk,bool up)=>new(){type=1,data=new InputUnion{keyboard=new KEYBDINPUT{wVk=vk,dwFlags=up?2u:0u}}};
    internal static bool Paste()=>SendInput(4,new[]{Key(VK_CONTROL,false),Key(VK_V,false),Key(VK_V,true),Key(VK_CONTROL,true)},Marshal.SizeOf<INPUT>())==4;
    // A non-mapped virtual key can prevent a lone Windows-key release opening Start.
    internal static void MaskStartMenu()=>SendInput(2,new[]{Key(0xFF,false),Key(0xFF,true)},Marshal.SizeOf<INPUT>());
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace WinClipboard;
internal sealed class Shortcut : IDisposable
{
    private readonly Native.HookProc callback;
    private readonly Dispatcher dispatcher;
    private readonly Action action;
    private readonly Func<bool> canNavigate;
    private readonly Action<int> navigate;
    private IntPtr hook;
    private bool suppressV, pendingToggle;
    private readonly HashSet<int> consumedNavigation=new();
    public bool Enabled { get; private set; }
    public Shortcut(Dispatcher dispatcher,Action action,Func<bool> canNavigate,Action<int> navigate)
    {this.dispatcher=dispatcher;this.action=action;this.canNavigate=canNavigate;this.navigate=navigate;callback=OnKey;}
    public bool SetEnabled(bool enabled)
    {
        // Keep the hook available for popup navigation even when Win+V interception is disabled.
        if(hook==IntPtr.Zero)hook=Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL,callback,Native.GetModuleHandle(null),0);
        Enabled=enabled&&hook!=IntPtr.Zero;
        if(!Enabled)pendingToggle=false;
        return Enabled;
    }
    private IntPtr OnKey(int code,IntPtr wParam,IntPtr lParam)
    {
        if(code<0)return Native.CallNextHookEx(hook,code,wParam,lParam);
        var key=Marshal.PtrToStructure<Native.KeyboardHook>(lParam);
        if((key.flags&0x10)!=0)return Native.CallNextHookEx(hook,code,wParam,lParam);
        int vk=(int)key.vkCode,message=wParam.ToInt32();
        bool up=message==Native.WM_KEYUP||message==Native.WM_SYSKEYUP;
        bool down=message==Native.WM_KEYDOWN||message==Native.WM_SYSKEYDOWN;
        if(vk==Native.VK_V){
            if(up&&suppressV){suppressV=false;return new IntPtr(1);}
            if(down&&suppressV)return new IntPtr(1);
            if(down&&Enabled&&(Native.Down(Native.VK_LWIN)||Native.Down(Native.VK_RWIN))&&!Native.Down(Native.VK_CONTROL)&&!Native.Down(Native.VK_SHIFT)&&!Native.Down(Native.VK_MENU)){
                suppressV=true;
                if(!pendingToggle){
                    pendingToggle=true;
                    // Mask the lone logo-key release immediately, not from a delayed UI callback.
                    Native.MaskStartMenu();
                }
                return new IntPtr(1);
            }
        }
        if(up&&pendingToggle&&(vk==Native.VK_LWIN||vk==Native.VK_RWIN)){
            int other=vk==Native.VK_LWIN?Native.VK_RWIN:Native.VK_LWIN;
            if(!Native.Down(other)){
                pendingToggle=false;
                // The shell sees the masked key release before the panel is displayed.
                dispatcher.BeginInvoke(DispatcherPriority.Input,action);
            }
        }
        // Only consume explicit navigation keys while the non-activating popup is visible.
        // No typed text is collected or stored. Ordinary keys continue to the destination.
        if(vk==Native.VK_UP||vk==Native.VK_DOWN||vk==Native.VK_RETURN||vk==Native.VK_ESCAPE||vk==Native.VK_DELETE){
            if(up&&consumedNavigation.Remove(vk))return new IntPtr(1);
            if(down&&consumedNavigation.Contains(vk)){
                if((vk==Native.VK_UP||vk==Native.VK_DOWN)&&canNavigate())dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>navigate(vk)));
                return new IntPtr(1);
            }
            if(down&&canNavigate()&&!Native.Down(Native.VK_LWIN)&&!Native.Down(Native.VK_RWIN)&&!Native.Down(Native.VK_CONTROL)&&!Native.Down(Native.VK_SHIFT)&&!Native.Down(Native.VK_MENU)){
                consumedNavigation.Add(vk);dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>navigate(vk)));return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(hook,code,wParam,lParam);
    }
    public void Dispose(){Enabled=false;pendingToggle=false;if(hook!=IntPtr.Zero){Native.UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}consumedNavigation.Clear();}
}

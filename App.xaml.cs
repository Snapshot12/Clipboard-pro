using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace WinClipboard;
public partial class App : Application
{
    private const int HotkeyId=0x43;
    private Mutex? mutex;
    private EventWaitHandle? launchSignal;
    private RegisteredWaitHandle? launchWait;
    private System.Drawing.Icon? trayIcon;
    private bool ownsMutex;
    private History? history;
    private ClipboardPanel? panel;
    private HwndSource? listener;
    private Shortcut? shortcut;
    private Forms.NotifyIcon? tray;
    private bool listening, fallbackRegistered, paused, selecting;
    private uint lastSeen;
    private int captureGeneration;
    private IntPtr target, targetFocus;
    private Forms.ToolStripMenuItem? pauseItem,winVItem,startupItem;
    internal bool Exiting{get;private set;}
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        launchSignal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\WinClipboard.OpenPanel.V4");
        mutex=new Mutex(true,@"Local\WinClipboard.SingleInstance",out ownsMutex);
        if(!ownsMutex){launchSignal.Set();Shutdown();return;}
        try{
            history=new History();panel=new ClipboardPanel(history,SelectItem);MainWindow=panel;
            listener=new HwndSource(new HwndSourceParameters("WinClipboard.Listener"){Width=0,Height=0,WindowStyle=0,ParentWindow=new IntPtr(-3)});
            listener.AddHook(WindowProc);lastSeen=Native.GetClipboardSequenceNumber();
            listening=Native.AddClipboardFormatListener(listener.Handle);
            if(!listening)throw new Win32Exception(Marshal.GetLastWin32Error(),"Could not subscribe to clipboard changes.");
            fallbackRegistered=Native.RegisterHotKey(listener.Handle,HotkeyId,Native.MOD_CONTROL|Native.MOD_ALT|Native.MOD_NOREPEAT,Native.VK_V);
            shortcut=new Shortcut(Dispatcher,TogglePanel,()=>panel?.CanNavigatePassively==true,vk=>panel?.Navigate(vk));shortcut.SetEnabled(true);CreateTray();
            launchWait=ThreadPool.RegisterWaitForSingleObject(launchSignal,(_,_)=>{if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(OpenFromLauncher));},null,Timeout.Infinite,false);
            if(!Array.Exists(e.Args,a=>a.Equals("--background",StringComparison.OrdinalIgnoreCase)))OpenFromLauncher();
            if(!shortcut.Enabled||!fallbackRegistered)Notify("Some shortcuts could not be registered. Use the tray icon to open Clipboard.");
            else if(!Array.Exists(e.Args,a=>a.Equals("--background",StringComparison.OrdinalIgnoreCase)))Notify("Running in the notification area. Press Win+V or Ctrl+Alt+V.");
            if(history.StorageError!=null)Notify(history.StorageError);
        }catch(Exception ex){MessageBox.Show(ex.Message,"WinClipboard startup error",MessageBoxButton.OK,MessageBoxImage.Error);Shutdown();}
    }
    private IntPtr WindowProc(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(msg==Native.WM_CLIPBOARDUPDATE){uint seq=Native.GetClipboardSequenceNumber();if(seq!=lastSeen){lastSeen=seq;int generation=++captureGeneration;if(!paused)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Capture(seq,generation)));}}
        else if(msg==Native.WM_HOTKEY&&wParam.ToInt32()==HotkeyId){handled=true;TogglePanel();}
        return IntPtr.Zero;
    }
    private async void Capture(uint sequence,int generation)
    {
        for(int attempt=0;attempt<6;attempt++){
            if(Exiting||paused||generation!=captureGeneration||Native.GetClipboardSequenceNumber()!=sequence)return;
            try{var items=History.ReadClipboard();if(generation==captureGeneration&&Native.GetClipboardSequenceNumber()==sequence){foreach(var item in items){if(!history!.Add(item))Notify(history.StorageError??"Could not save clipboard item.");}panel?.SetStatus(history!.StorageError);}return;}
            catch(ExternalException){await Task.Delay(35*(attempt+1));}
            catch(Exception ex){Debug.WriteLine("Clipboard read skipped: "+ex.Message);return;}
        }
    }
    private void TogglePanel(){if(Exiting||panel==null||selecting)return;if(panel.IsVisible){panel.Dismiss();return;}target=Native.GetForegroundWindow();if(Native.IsOwnWindow(target))target=IntPtr.Zero;targetFocus=Native.FocusedChild(target);panel.Open(Native.Anchor(target),target,true);}
    private void OpenFromTray(){if(Exiting||panel==null||selecting)return;if(panel.IsVisible){panel.Dismiss();return;}OpenFromLauncher();}
    private void OpenFromLauncher(){if(Exiting||panel==null||selecting)return;target=IntPtr.Zero;targetFocus=IntPtr.Zero;if(panel.IsVisible){panel.EnableKeyboardInput();return;}panel.Open(Native.Anchor(Native.GetForegroundWindow()),IntPtr.Zero,false);}
    private async void SelectItem(ClipItem item,bool paste)
    {
        if(selecting||panel==null||history==null)return;selecting=true;
        try{
            for(int i=0;;i++){
                try{History.WriteClipboard(item);lastSeen=Native.GetClipboardSequenceNumber();captureGeneration++;break;}
                catch(ExternalException) when(i<5){await Task.Delay(40*(i+1));}
            }
            if(!history.Promote(item)&&history.StorageError!=null)Notify(history.StorageError);
            // Restore only after explicit activation (search/menu), and never steal focus from an unrelated app.
            if(paste&&target!=IntPtr.Zero&&Native.IsWindow(target)&&Native.IsOwnWindow(Native.GetForegroundWindow()))Native.SetForegroundWindow(target);
            panel.Dismiss();
            if(!paste)return;
            if(target==IntPtr.Zero||!Native.IsWindow(target)){Notify("Item copied. Press Ctrl+V in your destination.");return;}
            // Wait for the user to release shortcut modifiers before sending Ctrl+V.
            for(int i=0;i<40&&(Native.Down(Native.VK_LWIN)||Native.Down(Native.VK_RWIN)||Native.Down(Native.VK_CONTROL)||Native.Down(Native.VK_MENU)||Native.Down(Native.VK_SHIFT)||Native.Down(Native.VK_V));i++)await Task.Delay(25);
            if(Native.Down(Native.VK_LWIN)||Native.Down(Native.VK_RWIN)||Native.Down(Native.VK_CONTROL)||Native.Down(Native.VK_MENU)||Native.Down(Native.VK_SHIFT)||Native.Down(Native.VK_V)){Notify("Item copied. Release the keys and press Ctrl+V.");return;}
            if(Native.GetForegroundWindow()!=target){uint foregroundPid=0;Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out foregroundPid);if(foregroundPid==(uint)Environment.ProcessId||Native.GetForegroundWindow()==IntPtr.Zero){Native.SetForegroundWindow(target);await Task.Delay(75);}}
            // The passive path already has the original foreground and child focus; no activation or synthetic click is needed.
            IntPtr currentFocus=Native.FocusedChild(target);
            if(Native.GetForegroundWindow()!=target||(targetFocus!=IntPtr.Zero&&currentFocus!=targetFocus)||!Native.Paste())Notify("Item copied. Press Ctrl+V in your destination.");
        }catch(Exception ex){panel.SetStatus("Could not copy this item. "+ex.Message);if(!panel.IsVisible)Notify("Could not copy the item.");}
        finally{selecting=false;}
    }
    private void CreateTray()
    {
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("Open Clipboard",null,(_,_)=>Dispatcher.BeginInvoke(new Action(OpenFromTray)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        pauseItem=new Forms.ToolStripMenuItem("Pause clipboard history"){CheckOnClick=true};pauseItem.Click+=(_,_)=>{paused=pauseItem.Checked;captureGeneration++;lastSeen=Native.GetClipboardSequenceNumber();};menu.Items.Add(pauseItem);
        winVItem=new Forms.ToolStripMenuItem("Use Win+V shortcut"){Checked=shortcut!.Enabled,CheckOnClick=true};winVItem.Click+=(_,_)=>{bool requested=winVItem.Checked;winVItem.Checked=shortcut.SetEnabled(requested);if(requested&&!winVItem.Checked)Notify("Win+V hook could not be enabled.");};menu.Items.Add(winVItem);
        startupItem=new Forms.ToolStripMenuItem("Start with Windows"){Checked=StartupEnabled(),CheckOnClick=true};startupItem.Click+=(_,_)=>SetStartup(startupItem.Checked);menu.Items.Add(startupItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Clear history (keep pins and favorites)",null,(_,_)=>{history!.Clear();if(history.StorageError!=null)Notify(history.StorageError);});
        menu.Items.Add("Delete all history including pins and favorites",null,(_,_)=>{if(MessageBox.Show("Delete all clipboard history including pins and favorites?","WinClipboard",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes){history!.Clear(true);if(history.StorageError!=null)Notify(history.StorageError);}});
        menu.Items.Add("Windows clipboard settings",null,(_,_)=>{try{Process.Start(new ProcessStartInfo("ms-settings:clipboard"){UseShellExecute=true});}catch(Exception ex){Notify(ex.Message);}});
        menu.Items.Add(new Forms.ToolStripSeparator());menu.Items.Add("Exit",null,(_,_)=>Dispatcher.BeginInvoke(new Action(Shutdown)));
        try{var resource=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/WinClipboard.ico"));if(resource!=null){using var stream=resource.Stream;using var icon=new System.Drawing.Icon(stream);trayIcon=(System.Drawing.Icon)icon.Clone();}}catch(Exception ex){Debug.WriteLine(ex.Message);}
        tray=new Forms.NotifyIcon{Icon=trayIcon??System.Drawing.SystemIcons.Application,Text="WinClipboard — Win+V / Ctrl+Alt+V",ContextMenuStrip=menu,Visible=true};
        tray.MouseClick+=(_,a)=>{if(a.Button==Forms.MouseButtons.Left)Dispatcher.BeginInvoke(new Action(OpenFromTray));};
    }
    private void Notify(string text){if(tray==null)return;tray.BalloonTipTitle="WinClipboard";tray.BalloonTipText=text;tray.ShowBalloonTip(3000);}
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private static bool StartupEnabled(){try{using var key=Registry.CurrentUser.OpenSubKey(RunKey);return key?.GetValue("WinClipboard") is string;}catch{return false;}}
    private void SetStartup(bool enabled){try{using var key=Registry.CurrentUser.CreateSubKey(RunKey);if(enabled){string exe=Environment.ProcessPath??throw new InvalidOperationException("Executable path unavailable.");if(System.IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Run the built EXE before enabling startup.");key.SetValue("WinClipboard",$"\"{exe}\" --background");}else key.DeleteValue("WinClipboard",false);}catch(Exception ex){Notify(ex.Message);}finally{if(startupItem!=null)startupItem.Checked=StartupEnabled();}}
    protected override void OnExit(ExitEventArgs e){Exiting=true;captureGeneration++;launchWait?.Unregister(null);launchSignal?.Dispose();shortcut?.Dispose();if(listener!=null){if(listening)Native.RemoveClipboardFormatListener(listener.Handle);if(fallbackRegistered)Native.UnregisterHotKey(listener.Handle,HotkeyId);listener.RemoveHook(WindowProc);listener.Dispose();}if(tray!=null){tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Dispose();}trayIcon?.Dispose();if(ownsMutex)mutex?.ReleaseMutex();mutex?.Dispose();base.OnExit(e);}
}

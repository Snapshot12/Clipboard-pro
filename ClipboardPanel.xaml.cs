using System;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace WinClipboard;
public partial class ClipboardPanel : Window
{
    private readonly History history;
    private readonly Action<ClipItem,bool> choose;
    private ContextMenu? activeMenu;
    private bool closing, ready, dark, settingsReady, dragging;
    private Native.POINT? savedPosition;
    private bool passive, opening;
    private IntPtr destination, mouseHook;
    private HwndSource? source;
    private readonly Native.HookProc mouseCallback;
    private readonly DispatcherTimer watchTimer=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(50)};
    private readonly DispatcherTimer dragTimer=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
    private Native.POINT dragOrigin;
    private Native.RECT dragRect;
    private int openGeneration;
    private readonly FeedbackSounds feedback=new();
    private bool transparent, soundEnabled=true, taskbarEnabled=true;
    private int backgroundOpacity=78;
    private ClipCategory category=ClipCategory.Text;
    private ICollectionView? view;
    private readonly DispatcherTimer searchTimer=new(){Interval=TimeSpan.FromMilliseconds(150)};
    private string search="";
    internal ClipboardPanel(History history,Action<ClipItem,bool> choose)
    {
        this.history=history;this.choose=choose;mouseCallback=MouseHook;InitializeComponent();
        watchTimer.Tick+=(_,_)=>WatchForeground();dragTimer.Tick+=(_,_)=>MoveDrag();
        view=CollectionViewSource.GetDefaultView(history.Items);view.Filter=FilterItem;HistoryList.ItemsSource=view;
        searchTimer.Tick+=(_,_)=>{searchTimer.Stop();ApplySearch();};
        history.Items.CollectionChanged+=OnHistoryChanged;ready=true;TextTab.IsChecked=true;
        try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");dark=key?.GetValue("AppsUseLightTheme") is int n&&n==0;using var own=Registry.CurrentUser.OpenSubKey(@"Software\WinClipboard");if(own?.GetValue("DarkTheme") is int d)dark=d!=0;
            if(own?.GetValue("TransparentMode") is int t)transparent=t!=0;
            if(own?.GetValue("BackgroundOpacity") is int o)backgroundOpacity=Math.Clamp(o,35,100);
            if(own?.GetValue("FeedbackSound") is int a)soundEnabled=a!=0;
            if(own?.GetValue("ShowTaskbar") is int b)taskbarEnabled=b!=0;
            if(own?.GetValue("WindowX") is int x && own.GetValue("WindowY") is int y)savedPosition=new Native.POINT{X=x,Y=y};}catch{}
        TransparentCheck.IsChecked=transparent;OpacitySlider.Value=backgroundOpacity;SoundCheck.IsChecked=soundEnabled;TaskbarCheck.IsChecked=taskbarEnabled;settingsReady=true;
        ApplyAppearance();Refresh();
    }
    private bool FilterItem(object value)=>value is ClipItem item&&(category==ClipCategory.Favorites?item.Favorite:item.Category==category)&&(search.Length==0||item.Preview.Contains(search,StringComparison.OrdinalIgnoreCase)||item.Detail.Contains(search,StringComparison.OrdinalIgnoreCase)||item.TimeLabel.Contains(search,StringComparison.OrdinalIgnoreCase));
    private void OnHistoryChanged(object? sender,NotifyCollectionChangedEventArgs e)=>Refresh();
    private void Refresh(){
        if(!ready)return;
        int pictures=0,links=0,texts=0,favorites=0;
        foreach(var item in history.Items){if(item.IsImage)pictures++;else if(item.IsLink)links++;else texts++;if(item.Favorite)favorites++;}
        TextCount.Text=$"{texts:N0}";PictureCount.Text=$"{pictures:N0}";LinkCount.Text=$"{links:N0}";FavoriteCount.Text=$"{favorites:N0}";TotalCount.Text=$"{history.Items.Count:N0} saved";
        bool empty=HistoryList.Items.Count==0;EmptyState.Visibility=empty?Visibility.Visible:Visibility.Collapsed;HistoryList.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
        EmptyGlyph.Text=category switch{ClipCategory.Pictures=>"\uEB9F",ClipCategory.Links=>"\uE71B",ClipCategory.Favorites=>"\uE734",_=>"\uE77F"};
        EmptyTitle.Text=search.Length>0?"No matching items":category switch{ClipCategory.Pictures=>"No pictures copied yet",ClipCategory.Links=>"No links copied yet",ClipCategory.Favorites=>"No favorites yet",_=>"No text copied yet"};
        EmptyMessage.Text=search.Length>0?"Try a different search or clear the search box.":category switch{ClipCategory.Pictures=>"Copy a picture or take a screenshot. It will appear here automatically.",ClipCategory.Links=>"Copy a web address and it will appear here automatically.",ClipCategory.Favorites=>"Click the star on any text, picture or link to save it here.",_=>"Copy some text to see it here. Your history stays saved until you delete it."};
    }
    private void TabChanged(object sender,RoutedEventArgs e){if(!ready)return;category=ReferenceEquals(sender,PictureTab)?ClipCategory.Pictures:ReferenceEquals(sender,LinkTab)?ClipCategory.Links:ReferenceEquals(sender,FavoriteTab)?ClipCategory.Favorites:ClipCategory.Text;SearchBox.Text="";SearchHint.Text=category switch{ClipCategory.Pictures=>"Search dates or image sizes...",ClipCategory.Links=>"Search web addresses...",ClipCategory.Favorites=>"Search favorites...",_=>"Search text previews..."};ApplySearch();}
    private void SearchChanged(object sender,TextChangedEventArgs e){if(!ready)return;SearchHint.Visibility=SearchBox.Text.Length==0?Visibility.Visible:Visibility.Collapsed;searchTimer.Stop();searchTimer.Start();}
    private void ApplySearch(){searchTimer.Stop();search=SearchBox.Text.Trim();view?.Refresh();Refresh();}
    private void ClearSearchClick(object sender,RoutedEventArgs e){SearchBox.Clear();ApplySearch();if(IsActive)SearchBox.Focus();}
    private void ApplyTheme(){
        void Set(string key,string value)=>Resources[key]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        void Surface(string key,string value,double alpha){var color=(Color)ColorConverter.ConvertFromString(value);color.A=(byte)Math.Round(255*alpha);Resources[key]=new SolidColorBrush(color);}
        double opacity=transparent?backgroundOpacity/100.0:1.0;
        // Keep cards and text readable even when the backdrop is very transparent.
        double cardOpacity=transparent?Math.Max(.72,opacity):1.0;
        Surface("PanelBrush",dark?"#202020":"#F3F3F3",opacity);Set("ForegroundBrush",dark?"#F5F5F5":"#202020");Set("SecondaryBrush",dark?"#B7B7B7":"#626262");Surface("CardBrush",dark?"#2B2B2B":"#FFFFFF",cardOpacity);Set("HoverBrush",dark?"#363636":"#E9E9E9");Set("SelectedBrush",dark?"#243D50":"#E6F1FC");Set("LineBrush",dark?"#444444":"#D9D9D9");Set("AccentBrush",dark?"#60CDFF":"#0067C0");Set("FavoriteBrush",dark?"#FFD36A":"#9A6400");PanelSurface.Effect=transparent?null:new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=20,ShadowDepth=3,Opacity=.23,Color=Colors.Black};ThemeGlyph.Text=dark?"\uE706":"\uE708";
    }
    private void SettingsClick(object sender,RoutedEventArgs e)=>SettingsPanel.Visibility=SettingsPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
    private void AppearanceChanged(object sender,RoutedEventArgs e){if(!settingsReady)return;transparent=TransparentCheck.IsChecked==true;soundEnabled=SoundCheck.IsChecked==true;taskbarEnabled=TaskbarCheck.IsChecked==true;ApplyAppearance();SaveAppearance();}
    private void OpacityChanged(object sender,RoutedPropertyChangedEventArgs<double> e){if(!settingsReady)return;backgroundOpacity=(int)Math.Round(e.NewValue);ApplyAppearance();SaveAppearance();}
    private void ApplyAppearance(){OpacitySlider.IsEnabled=transparent;OpacityLabel.Text=$"{backgroundOpacity}%";if(ShowInTaskbar!=taskbarEnabled)ShowInTaskbar=taskbarEnabled;ApplyTheme();}
    private void SaveAppearance(){try{using var key=Registry.CurrentUser.CreateSubKey(@"Software\WinClipboard");key.SetValue("TransparentMode",transparent?1:0);key.SetValue("BackgroundOpacity",backgroundOpacity);key.SetValue("FeedbackSound",soundEnabled?1:0);key.SetValue("ShowTaskbar",taskbarEnabled?1:0);}catch{SetStatus("Could not save appearance settings.");}}
    private void ThemeClick(object sender,RoutedEventArgs e){dark=!dark;ApplyTheme();try{using var key=Registry.CurrentUser.CreateSubKey(@"Software\WinClipboard");key.SetValue("DarkTheme",dark?1:0);}catch{}}
    internal bool CanNavigatePassively=>passive&&IsVisible&&!opening&&!closing&&!dragging&&activeMenu?.IsOpen!=true&&!IsActive&&Native.GetForegroundWindow()==destination;
    internal void Open(Native.POINT anchor,IntPtr target,bool keepFocus)
    {
        if(IsVisible)return;
        opening=true;closing=false;passive=keepFocus;destination=target;openGeneration++;
        try{
            SetStatus(history.StorageError);
            ShowActivated=false;
            var handle=new WindowInteropHelper(this).EnsureHandle();
            if(source==null){source=HwndSource.FromHwnd(handle);source?.AddHook(PanelWindowProc);}
            Native.SetNoActivate(handle,keepFocus);
            var position=savedPosition??anchor;
            var area=Forms.Screen.FromPoint(new System.Drawing.Point(position.X,position.Y)).WorkingArea;
            // Both position changes happen while hidden, including any DPI transition.
            PanelSurface.BeginAnimation(OpacityProperty,null);PanelSurface.Opacity=0;
            Native.SetWindowPos(handle,IntPtr.Zero,area.Left+10,area.Top+10,0,0,Native.SWP_NOSIZE|Native.SWP_NOZORDER|Native.SWP_NOACTIVATE);
            UpdateLayout();
            if(savedPosition.HasValue)ClampPosition(handle,position,area);else Place(handle,anchor,area);
            if(HistoryList.Items.Count>0){HistoryList.SelectedIndex=0;HistoryList.ScrollIntoView(HistoryList.SelectedItem);}
            Show();
            // No activation, post-show reposition or focus request on the shortcut path.
            PanelSurface.Opacity=1;
            PanelSurface.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(115)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            if(!keepFocus)EnableKeyboardInput();
            mouseHook=Native.SetWindowsHookEx(Native.WH_MOUSE_LL,mouseCallback,Native.GetModuleHandle(null),0);
            watchTimer.Start();
        }finally{opening=false;}
    }
    private IntPtr PanelWindowProc(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(msg==Native.WM_MOUSEACTIVATE&&passive){handled=true;return new IntPtr(Native.MA_NOACTIVATE);}
        return IntPtr.Zero;
    }
    internal void EnableKeyboardInput()
    {
        // Search and ordinary launcher use deliberately request keyboard focus.
        passive=false;Native.SetNoActivate(new WindowInteropHelper(this).Handle,false);
        Activate();if(HistoryList.Items.Count>0)HistoryList.Focus();
    }
    private void SearchMouseDown(object sender,MouseButtonEventArgs e)
    {if(passive)EnableKeyboardInput();SearchBox.Focus();}
    private IntPtr MouseHook(int code,IntPtr wParam,IntPtr lParam)
    {
        int msg=wParam.ToInt32();
        if(code>=0&&IsVisible&&!opening&&!closing&&!dragging&&activeMenu?.IsOpen!=true&&(msg==0x201||msg==0x204||msg==0x207||msg==0x20B)){
            var point=Marshal.PtrToStructure<Native.MouseHook>(lParam).point;
            if(!Native.IsOwnWindow(Native.WindowFromPoint(point))){
                int generation=openGeneration;
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(generation==openGeneration&&IsVisible&&!dragging&&activeMenu?.IsOpen!=true)Dismiss();}));
            }
        }
        return Native.CallNextHookEx(mouseHook,code,wParam,lParam);
    }
    private void WatchForeground()
    {
        if(!IsVisible||opening||closing||dragging||activeMenu?.IsOpen==true)return;
        var foreground=Native.GetForegroundWindow();
        if(foreground==IntPtr.Zero||Native.IsOwnWindow(foreground))return;
        if(!passive||foreground!=destination)Dismiss();
    }
    internal void Navigate(int vk)
    {
        if(!CanNavigatePassively)return;
        if(vk==Native.VK_ESCAPE){Dismiss();return;}
        if(HistoryList.Items.Count==0)return;
        if(vk==Native.VK_UP||vk==Native.VK_DOWN){
            int index=HistoryList.SelectedIndex;
            HistoryList.SelectedIndex=index<0?0:Math.Clamp(index+(vk==Native.VK_UP?-1:1),0,HistoryList.Items.Count-1);
            HistoryList.ScrollIntoView(HistoryList.SelectedItem);return;
        }
        if(HistoryList.SelectedItem is not ClipItem item)return;
        if(vk==Native.VK_RETURN)choose(item,true);
        else if(vk==Native.VK_DELETE){history.Delete(item);SetStatus(history.StorageError);if(HistoryList.Items.Count>0)HistoryList.SelectedIndex=0;}
    }
    // Manual screen-coordinate dragging avoids the activating native DragMove modal loop.
    private void TitleDragMouseDown(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left||e.ButtonState!=MouseButtonState.Pressed||dragging)return;
        var handle=new WindowInteropHelper(this).Handle;
        if(handle==IntPtr.Zero||!Native.GetWindowRect(handle,out dragRect)||!Native.GetCursorPos(out dragOrigin))return;
        e.Handled=true;dragging=true;dragTimer.Start();
    }
    private void MoveDrag()
    {
        var handle=new WindowInteropHelper(this).Handle;
        if(!dragging||handle==IntPtr.Zero||!IsVisible){dragTimer.Stop();dragging=false;return;}
        if(Native.GetCursorPos(out var cursor)){
            Native.SetWindowPos(handle,IntPtr.Zero,dragRect.Left+cursor.X-dragOrigin.X,dragRect.Top+cursor.Y-dragOrigin.Y,0,0,Native.SWP_NOSIZE|Native.SWP_NOZORDER|Native.SWP_NOACTIVATE);
        }
        if(Native.Down(Native.VK_LBUTTON))return;
        dragTimer.Stop();dragging=false;
        if(!Native.GetWindowRect(handle,out var after)||(dragRect.Left==after.Left&&dragRect.Top==after.Top))return;
        var area=Forms.Screen.FromHandle(handle).WorkingArea;
        ClampPosition(handle,new Native.POINT{X=after.Left,Y=after.Top},area);
        if(!Native.GetWindowRect(handle,out var final))return;
        savedPosition=new Native.POINT{X=final.Left,Y=final.Top};
        try{using var key=Registry.CurrentUser.CreateSubKey(@"Software\WinClipboard");key.SetValue("WindowX",final.Left);key.SetValue("WindowY",final.Top);}
        catch{SetStatus("Could not save window position.");}
    }
    private static void ClampPosition(IntPtr handle,Native.POINT position,System.Drawing.Rectangle area)
    {
        if(!Native.GetWindowRect(handle,out var rect))return;
        int x=Math.Clamp(position.X,area.Left,Math.Max(area.Left,area.Right-(rect.Right-rect.Left)));
        int y=Math.Clamp(position.Y,area.Top,Math.Max(area.Top,area.Bottom-(rect.Bottom-rect.Top)));
        Native.SetWindowPos(handle,IntPtr.Zero,x,y,0,0,Native.SWP_NOSIZE|Native.SWP_NOZORDER|Native.SWP_NOACTIVATE);
    }
    private void ResetWindowPosition()
    {
        savedPosition=null;
        try{using var key=Registry.CurrentUser.CreateSubKey(@"Software\WinClipboard");key.DeleteValue("WindowX",false);key.DeleteValue("WindowY",false);SetStatus("Position reset. Reopen to show near the cursor.");}
        catch{SetStatus("Could not reset saved window position.");}
    }
    private static void Place(IntPtr handle,Native.POINT anchor,System.Drawing.Rectangle area)
    {
        if(!Native.GetWindowRect(handle,out var rect))return;int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        int x=Math.Max(area.Left,Math.Min(anchor.X,area.Right-w));int y=anchor.Y+h>area.Bottom?anchor.Y-h-12:anchor.Y;
        y=Math.Max(area.Top,Math.Min(y,area.Bottom-h));Native.SetWindowPos(handle,IntPtr.Zero,x,y,0,0,Native.SWP_NOSIZE|Native.SWP_NOZORDER|Native.SWP_NOACTIVATE);
    }
    internal void Dismiss(){closing=true;openGeneration++;watchTimer.Stop();dragTimer.Stop();dragging=false;if(mouseHook!=IntPtr.Zero){Native.UnhookWindowsHookEx(mouseHook);mouseHook=IntPtr.Zero;}if(activeMenu!=null)activeMenu.IsOpen=false;PanelSurface.BeginAnimation(OpacityProperty,null);Hide();passive=false;}
    internal void SetStatus(string? text){StatusText.Text=text??"";StatusText.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;}
    private void CloseClick(object sender,RoutedEventArgs e)=>Dismiss();
    private void PanelDeactivated(object? sender,EventArgs e){int generation=openGeneration;Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(generation==openGeneration&&!passive&&!opening&&!closing&&!dragging&&!IsActive&&activeMenu?.IsOpen!=true)WatchForeground();}));}
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e){if(!((App)Application.Current).Exiting){e.Cancel=true;Dismiss();}else{history.Items.CollectionChanged-=OnHistoryChanged;searchTimer.Stop();watchTimer.Stop();dragTimer.Stop();if(mouseHook!=IntPtr.Zero){Native.UnhookWindowsHookEx(mouseHook);mouseHook=IntPtr.Zero;}source?.RemoveHook(PanelWindowProc);feedback.Dispose();}base.OnClosing(e);}
    private void ItemClick(object sender,RoutedEventArgs e){if(((FrameworkElement)sender).DataContext is ClipItem item)choose(item,true);}
    private void PanelKeyDown(object sender,KeyEventArgs e){
        if(e.Key==Key.Escape){Dismiss();e.Handled=true;return;}
        if(activeMenu?.IsOpen==true)return;
        if(SearchBox.IsKeyboardFocusWithin||SettingsPanel.IsKeyboardFocusWithin)return;
        if(e.Key==Key.Up||e.Key==Key.Down){if(HistoryList.Items.Count>0){HistoryList.SelectedIndex=HistoryList.SelectedIndex<0?0:Math.Clamp(HistoryList.SelectedIndex+(e.Key==Key.Up?-1:1),0,HistoryList.Items.Count-1);HistoryList.ScrollIntoView(HistoryList.SelectedItem);}e.Handled=true;return;}
        if(e.Key==Key.Enter&&HistoryList.SelectedItem is ClipItem item){choose(item,true);e.Handled=true;}
        else if(e.Key==Key.Delete&&HistoryList.SelectedItem is ClipItem selected){history.Delete(selected);SetStatus(history.StorageError);if(HistoryList.Items.Count>0)HistoryList.SelectedIndex=0;e.Handled=true;}
    }
    private MenuItem Option(string text,Action action){var entry=new MenuItem{Header=text};entry.Click+=(_,_)=>action();return entry;}
    private void OpenMenu(FrameworkElement target,params MenuItem[] entries){
        if(activeMenu!=null)activeMenu.IsOpen=false;var menu=new ContextMenu{PlacementTarget=target,Placement=PlacementMode.Bottom,Background=(Brush)Resources["CardBrush"],Foreground=(Brush)Resources["ForegroundBrush"],BorderBrush=(Brush)Resources["LineBrush"]};
        foreach(var item in entries)menu.Items.Add(item);activeMenu=menu;
        menu.Closed+=(_,_)=>{if(activeMenu==menu)activeMenu=null;};menu.IsOpen=true;
    }
    private void AnimateFeedback(FrameworkElement? element,bool enabled,bool favorite){
        if(soundEnabled)feedback.Play(enabled?(favorite?"Favorite":"Pin"):"Remove");
        if(element is not Button button||button.Content is not FrameworkElement glyph)return;
        var scale=new ScaleTransform(1,1);glyph.RenderTransformOrigin=new Point(.5,.5);glyph.RenderTransform=scale;
        var bounce=new DoubleAnimationUsingKeyFrames();
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(.82,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(enabled?1.34:1.15,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95)),new QuadraticEase{EasingMode=EasingMode.EaseOut}));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(245)),new CubicEase{EasingMode=EasingMode.EaseOut}));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,bounce);scale.BeginAnimation(ScaleTransform.ScaleYProperty,bounce);
    }
    private async void ChangeFavorite(ClipItem item,FrameworkElement? element=null){
        if(!history.ToggleFavorite(item)){SetStatus(history.StorageError);return;}
        SetStatus(history.StorageError);AnimateFeedback(element,item.Favorite,true);Refresh();
        if(category==ClipCategory.Favorites){
            if(!item.Favorite&&element!=null)await Task.Delay(255);
            if(((App)Application.Current).Exiting)return;
            view?.Refresh();Refresh();
        }
    }
    private void FavoriteClick(object sender,RoutedEventArgs e){if(sender is FrameworkElement element&&element.DataContext is ClipItem item)ChangeFavorite(item,element);}
    private void PinClick(object sender,RoutedEventArgs e){if(sender is FrameworkElement element&&element.DataContext is ClipItem item){if(history.TogglePin(item))AnimateFeedback(element,item.Pinned,false);SetStatus(history.StorageError);}}
    private void ItemMenuClick(object sender,RoutedEventArgs e){var element=(FrameworkElement)sender;if(element.DataContext is not ClipItem item)return;
        OpenMenu(element,Option(item.Favorite?"Remove from favorites":"Add to favorites",()=>ChangeFavorite(item)),Option("Delete",()=>{history.Delete(item);SetStatus(history.StorageError);}),Option("Copy without pasting",()=>choose(item,false)));
    }
    private void HeaderMenuClick(object sender,RoutedEventArgs e){
        var current=category;
        var categoryOption=current==ClipCategory.Favorites
            ?Option("Remove all favorites (keep originals)",()=>{if(MessageBox.Show(this,"Remove every favorite star? Your saved items will remain in their original categories.","Clipboard",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){history.ClearFavorites();view?.Refresh();Refresh();SetStatus(history.StorageError);}})
            :Option($"Clear {current.ToString().ToLowerInvariant()} (keep pins and favorites)",()=>{history.Clear(false,current);SetStatus(history.StorageError);});
        OpenMenu((FrameworkElement)sender,Option("Reset window position",ResetWindowPosition),categoryOption,Option("Clear all (keep pins and favorites)",()=>{history.Clear();SetStatus(history.StorageError);}),Option("Delete all including pins and favorites",()=>{if(MessageBox.Show(this,"Delete every saved clipboard item, including pins and favorites?","Clipboard",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes){history.Clear(true);SetStatus(history.StorageError);}}));
    }
}

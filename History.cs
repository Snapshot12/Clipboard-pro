using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media.Imaging;

namespace WinClipboard;
public sealed class ClipPayload
{
    public string? Text {get;set;}
    public string? Html {get;set;}
    public byte[]? Png {get;set;}
}
internal enum ClipCategory { Text, Pictures, Links, Favorites }
public sealed class ClipItem : INotifyPropertyChanged
{
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Fingerprint {get;set;}="";
    public bool IsImage {get;set;}
    // Nullable for migration from V2 metadata; original payload is never changed.
    public bool? LinkClassification {get;set;}
    [JsonIgnore] public bool IsLink=>!IsImage&&LinkClassification==true;
    [JsonIgnore] internal ClipCategory Category=>IsImage?ClipCategory.Pictures:IsLink?ClipCategory.Links:ClipCategory.Text;
    private bool favorite;
    public bool Favorite {get=>favorite;set{favorite=value;Changed(nameof(Favorite));}}
    internal static bool DetectLink(string? text){
        if(string.IsNullOrWhiteSpace(text))return false;
        var candidate=text.Trim();
        if(candidate.Any(char.IsWhiteSpace))return false;
        if(candidate.StartsWith("www.",StringComparison.OrdinalIgnoreCase))candidate="https://"+candidate;
        return Uri.TryCreate(candidate,UriKind.Absolute,out var uri)
            &&(uri.Scheme==Uri.UriSchemeHttp||uri.Scheme==Uri.UriSchemeHttps)
            &&!string.IsNullOrEmpty(uri.Host);
    }
    public string Preview {get;set;}="";
    public int PixelWidth {get;set;}
    public int PixelHeight {get;set;}
    public long Size {get;set;}
    private DateTime copiedAt=DateTime.Now;
    public DateTime CopiedAt {get=>copiedAt;set{copiedAt=value;Changed(nameof(CopiedAt));Changed(nameof(TimeLabel));}}
    private bool pinned;
    public bool Pinned {get=>pinned;set{pinned=value;Changed(nameof(Pinned));}}
    [JsonIgnore] public string TimeLabel=>CopiedAt.ToString("MMM d, HH:mm");
    [JsonIgnore] public string Detail=>IsImage?$"{PixelWidth} × {PixelHeight}  •  {Size/1024.0:N0} KB":$"{Size:N0} characters";
    [JsonIgnore] internal string PayloadPath {get;set;}="";
    private WeakReference<BitmapSource>? thumbnail;
    [JsonIgnore] public BitmapSource? Image {
        get {
            if(!IsImage)return null;
            if(thumbnail!=null&&thumbnail.TryGetTarget(out var cached))return cached;
            try{var payload=LoadPayload();var result=Decode(payload.Png!,Math.Min(320,PixelWidth));thumbnail=new(result);return result;}
            catch{return null;}
        }
    }
    internal ClipPayload LoadPayload()=>JsonSerializer.Deserialize<ClipPayload>(Dpapi.Transform(File.ReadAllBytes(PayloadPath),false))??throw new IOException("Clipboard content is missing.");
    internal static BitmapSource Decode(byte[] bytes,int width=0){using var stream=new MemoryStream(bytes);var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;if(width>0)img.DecodePixelWidth=width;img.StreamSource=stream;img.EndInit();img.Freeze();return img;}
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
}
internal sealed class History
{
    private readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WinClipboard");
    private string DirectoryPath=>Path.Combine(root,"history-v2");
    private readonly Dictionary<string,ClipItem> byHash=new(StringComparer.Ordinal);
    public ObservableCollection<ClipItem> Items {get;}=new();
    public string? StorageError {get;private set;}
    private string Meta(string id)=>Path.Combine(DirectoryPath,id+".meta");
    private string Payload(string id)=>Path.Combine(DirectoryPath,id+".clip");
    public History(){
        try{
            Directory.CreateDirectory(DirectoryPath);
            var loaded=new List<ClipItem>();
            foreach(var file in Directory.EnumerateFiles(DirectoryPath,"*.meta")){
                try{
                    var item=JsonSerializer.Deserialize<ClipItem>(Dpapi.Transform(File.ReadAllBytes(file),false))??throw new IOException("Invalid metadata.");
                    if(!Guid.TryParseExact(item.Id,"N",out _)||Path.GetFileNameWithoutExtension(file)!=item.Id)throw new IOException("Invalid item identifier.");
                    item.PayloadPath=Payload(item.Id);
                    if(!File.Exists(item.PayloadPath))throw new IOException("Payload missing.");
                    if(!item.LinkClassification.HasValue){
                        try{item.LinkClassification=!item.IsImage&&ClipItem.DetectLink(item.LoadPayload().Text);SaveMeta(item);}
                        catch(Exception ex){item.LinkClassification=null;StorageError="Some link classifications could not be migrated: "+ex.Message;}
                    }
                    loaded.Add(item);
                }catch(Exception ex){StorageError="Some saved entries could not be loaded: "+ex.Message;}
            }
            foreach(var item in loaded.OrderByDescending(i=>i.CopiedAt)){Items.Add(item);byHash.TryAdd(item.Fingerprint,item);}
            MigrateLegacy();
        }catch(Exception ex){StorageError="History could not be loaded: "+ex.Message;}
    }
    private sealed class LegacyItem {public LegacyItem(){} public string? Text{get;set;}public string? Html{get;set;}public byte[]? Png{get;set;}public DateTime CopiedAt{get;set;}public bool Pinned{get;set;}}
    private void MigrateLegacy(){
        var path=Path.Combine(root,"pinned.dat");if(!File.Exists(path))return;
        try{
            var old=JsonSerializer.Deserialize<LegacyItem[]>(Dpapi.Transform(File.ReadAllBytes(path),false))??Array.Empty<LegacyItem>();
            foreach(var i in old.OrderBy(x=>x.CopiedAt)){
                if(!Add(new ClipPayload{Text=i.Text,Html=i.Html,Png=i.Png},i.Pinned,i.CopiedAt))return;
            }
            File.Delete(path);
        }catch(Exception ex){StorageError="Old pins could not be imported: "+ex.Message;}
    }
    private static void AtomicWrite(string path,byte[] data){var temp=path+".tmp";try{File.WriteAllBytes(temp,data);File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);}}
    private void SaveMeta(ClipItem item)=>AtomicWrite(Meta(item.Id),Dpapi.Transform(JsonSerializer.SerializeToUtf8Bytes(item),true));
    public bool Add(ClipPayload payload,bool pinned=false,DateTime? date=null){
        try{
            var data=JsonSerializer.SerializeToUtf8Bytes(payload);
            var hash=Convert.ToHexString(SHA256.HashData(data));
            if(byHash.TryGetValue(hash,out var existing)){
                if(pinned&&!existing.Pinned){if(!TogglePin(existing))return false;}
                return date.HasValue&&date.Value<=existing.CopiedAt?true:Promote(existing,date);
            }
            var text=payload.Text??payload.Html??"Formatted text";
            var item=new ClipItem{Fingerprint=hash,IsImage=payload.Png!=null,LinkClassification=payload.Png==null&&ClipItem.DetectLink(payload.Text),Preview=payload.Png!=null?"Picture":text.Length>2000?text[..2000]+"…":text,Size=payload.Png?.LongLength??text.Length,CopiedAt=date??DateTime.Now,Pinned=pinned};
            if(payload.Png!=null){using var stream=new MemoryStream(payload.Png);var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);item.PixelWidth=decoder.Frames[0].PixelWidth;item.PixelHeight=decoder.Frames[0].PixelHeight;}
            Directory.CreateDirectory(DirectoryPath);item.PayloadPath=Payload(item.Id);
            AtomicWrite(item.PayloadPath,Dpapi.Transform(data,true));
            try{SaveMeta(item);}catch{File.Delete(item.PayloadPath);throw;}
            byHash[hash]=item;
            int index=0;while(index<Items.Count&&Items[index].CopiedAt>item.CopiedAt)index++;
            Items.Insert(index,item);StorageError=null;return true;
        }catch(Exception ex){StorageError="Clipboard item could not be saved: "+ex.Message;return false;}
    }
    public bool Promote(ClipItem item,DateTime? date=null){
        if(!Items.Contains(item))return false;
        var old=item.CopiedAt;item.CopiedAt=date??DateTime.Now;
        try{SaveMeta(item);int index=Items.IndexOf(item);int target=0;foreach(var other in Items){if(other==item)continue;if(other.CopiedAt>item.CopiedAt)target++;else break;}if(index!=target)Items.Move(index,target);StorageError=null;return true;}
        catch(Exception ex){item.CopiedAt=old;StorageError="Could not update history: "+ex.Message;return false;}
    }
    public bool TogglePin(ClipItem item){item.Pinned=!item.Pinned;try{SaveMeta(item);StorageError=null;return true;}catch(Exception ex){item.Pinned=!item.Pinned;StorageError="Could not update pin: "+ex.Message;return false;}}
    public bool ToggleFavorite(ClipItem item){
        if(!Items.Contains(item))return false;
        item.Favorite=!item.Favorite;
        try{SaveMeta(item);StorageError=null;return true;}
        catch(Exception ex){item.Favorite=!item.Favorite;StorageError="Could not update favorite: "+ex.Message;return false;}
    }
    public void ClearFavorites(){
        string? failure=null;
        foreach(var item in Items.Where(i=>i.Favorite).ToArray())if(!ToggleFavorite(item))failure=StorageError;
        StorageError=failure;
    }
    public bool Delete(ClipItem item){
        try{
            // Remove the content first; if this fails keep the entry visible.
            File.Delete(item.PayloadPath);Items.Remove(item);byHash.Remove(item.Fingerprint);File.Delete(Meta(item.Id));StorageError=null;return true;
        }catch(Exception ex){StorageError="Could not fully delete item: "+ex.Message;return false;}
    }
    public void Clear(bool includeProtected=false,ClipCategory? category=null){
        string? failure=null;
        foreach(var item in Items.Where(i=>(includeProtected||(!i.Pinned&&!i.Favorite))&&(!category.HasValue||i.Category==category.Value)).ToArray())if(!Delete(item))failure=StorageError;
        StorageError=failure;
    }
    public static List<ClipPayload> ReadClipboard(){
        var result=new List<ClipPayload>();var data=Clipboard.GetDataObject();if(data==null)return result;
        if(data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing",false))return result;
        if(data.GetDataPresent("CanIncludeInClipboardHistory",false)){
            var value=data.GetData("CanIncludeInClipboardHistory",false);
            bool allowed=value switch{int n=>n!=0,uint n=>n!=0,byte[] b when b.Length>=4=>BitConverter.ToUInt32(b,0)!=0,MemoryStream s when s.Length>=4=>BitConverter.ToUInt32(s.ToArray(),0)!=0,_=>false};if(!allowed)return result;
        }
        var text=new ClipPayload();
        if(data.GetDataPresent(DataFormats.UnicodeText))text.Text=data.GetData(DataFormats.UnicodeText) as string;
        if(data.GetDataPresent(DataFormats.Html))text.Html=data.GetData(DataFormats.Html) as string;
        if(!string.IsNullOrEmpty(text.Text)||!string.IsNullOrEmpty(text.Html))result.Add(text);
        if(Clipboard.ContainsImage()){
            var image=Clipboard.GetImage();if(image!=null&&image.PixelWidth>0&&image.PixelHeight>0){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=new MemoryStream();encoder.Save(stream);result.Add(new ClipPayload{Png=stream.ToArray()});}
        }
        return result;
    }
    public static void WriteClipboard(ClipItem item){
        var payload=item.LoadPayload();var data=new DataObject();
        if(payload.Text!=null)data.SetData(DataFormats.UnicodeText,payload.Text);
        if(payload.Html!=null)data.SetData(DataFormats.Html,payload.Html);
        if(payload.Png!=null)data.SetData(DataFormats.Bitmap,ClipItem.Decode(payload.Png));
        Clipboard.SetDataObject(data,true);
    }
}
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)] private struct Blob{public int size;public IntPtr data;}
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CryptProtectData(ref Blob input,string? description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true,CharSet=CharSet.Unicode)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CryptUnprotectData(ref Blob input,IntPtr description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr ptr);
    public static byte[] Transform(byte[] bytes,bool protect){
        var input=new Blob{size=bytes.Length,data=Marshal.AllocHGlobal(bytes.Length)};Blob output=default;
        try{Marshal.Copy(bytes,0,input.data,bytes.Length);bool ok=protect?CryptProtectData(ref input,null,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output):CryptUnprotectData(ref input,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,1,out output);if(!ok)throw new Win32Exception(Marshal.GetLastWin32Error());var result=new byte[output.size];Marshal.Copy(output.data,result,0,result.Length);return result;}
        finally{Marshal.FreeHGlobal(input.data);if(output.data!=IntPtr.Zero)LocalFree(output.data);}
    }
}

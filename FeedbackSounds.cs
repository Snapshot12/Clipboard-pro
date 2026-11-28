using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Windows;

namespace WinClipboard;
internal sealed class FeedbackSounds : IDisposable
{
    private readonly Dictionary<string,(SoundPlayer Player,MemoryStream Stream)> sounds=new();
    private SoundPlayer? current;
    public void Play(string name){
        try{
            if(!sounds.TryGetValue(name,out var sound)){
                var resource=Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}.wav"));
                if(resource==null)return;
                using var input=resource.Stream;var stream=new MemoryStream();input.CopyTo(stream);stream.Position=0;
                var player=new SoundPlayer(stream);
                try{player.Load();}catch{player.Dispose();stream.Dispose();throw;}
                sound=(player,stream);sounds.Add(name,sound);
            }
            current?.Stop();current=sound.Player;current.Play();
        }catch(Exception ex){System.Diagnostics.Debug.WriteLine("Feedback sound unavailable: "+ex.Message);}
    }
    public void Dispose(){try{current?.Stop();}catch{}foreach(var sound in sounds.Values){sound.Player.Dispose();sound.Stream.Dispose();}sounds.Clear();current=null;}
}

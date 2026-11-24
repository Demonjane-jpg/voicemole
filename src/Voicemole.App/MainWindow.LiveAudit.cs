using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NAudio.Wave;
using Voicemole.Core;

namespace Voicemole.App;
public partial class MainWindow
{
    // Explicit CLI integration mode, isolated data, real microphone/AI/WASAPI routes.
    private async Task VerifyLiveAudioControls()
    {
        if(!File.Exists(Path.Combine(store.Root,"live-qa.marker")))throw new InvalidOperationException("Live checks require an isolated QA workspace.");
        var checks=new Dictionary<string,bool>();string? failure=null;object? measured=null;
        void Check(bool ok,string name) { checks[name]=ok;if(!ok)throw new InvalidOperationException(name); }
        async Task Wait(Func<bool> condition,int seconds=100)
        { var deadline=DateTime.UtcNow.AddSeconds(seconds);while(!condition()) { if(DateTime.UtcNow>deadline)throw new TimeoutException("Live control transition timed out: "+StatusText.Text);await Task.Delay(40); } }
        async Task Press(Button button)
        { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Wait(()=>!sessionChanging&&currentJob==null&&!audio.IsStopping&&!finishingRecording); }
        async Task Toggle(CheckBox box,bool value)
        { box.IsChecked=value;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));await Wait(()=>!sessionChanging&&currentJob==null&&!audio.IsStopping); }
        try
        {
            string fixture=Path.Combine(store.Root,"reference.wav");Check(File.Exists(fixture),"synthetic reference exists in isolated workspace");
            var first=new VoiceProfile { Name="Live QA One",References=[fixture],Audio=new() {LiveBlockMs=240} };
            var second=new VoiceProfile { Name="Live QA Two",References=[fixture],Audio=new() {LiveBlockMs=240} };
            store.Voices.Clear();store.Voices.AddRange([first,second]);store.Save();RefreshVoices(first.Id);RefreshDevices();
            Check(MicrophonePicker.SelectedItem is AudioDevice {IsVirtual:false},"physical microphone is available");
            Check(MonitorPicker.SelectedItem is AudioDevice {IsHeadphones:true,IsVirtual:false},"physical headphones are available");
            FastMode.IsChecked=true;Screens.SelectedIndex=3;
            auditConfirm=_=>true;
            await Press(LibraryTestButton);
            Check(audio.IsRunning&&conversionOn&&!audio.Bypass&&privatePreview&&activeVoiceId==first.Id,"library Test Voice starts real converted private preview");
            Check(audio.Router.Broadcast==null&&BroadcastEnabled.IsChecked==false,"private preview opens no virtual output");
            await Wait(()=>audio.Router.ConvertedSamples>48000&&audio.Router.Monitor?.FramesRead>24000,15);
            Check(audio.Router.CapturedSamples>0&&audio.Router.Monitor?.FramesRead>0,"actual microphone converts into headphone frames before any recording");
            measured=audio.Diagnostics();
            await Press(SaveDiagnosticsButton);Check(Directory.Exists(Path.Combine(store.Data,"diagnostics")),"active diagnostics control saves actual measured pipeline data");
            await Press(MuteButton);await Task.Delay(300);Check(audio.Muted&&audio.Router.Monitor?.Peak==0,"Mute silences actual live headphone samples");await Press(MuteButton);
            await Press(StartLiveButton);
            Check(audio.IsRunning&&audio.Bypass&&!conversionOn&&audio.Router.Broadcast==null,"Voice Changer Off leaves explicit original headphone monitoring only");
            await Press(StartLiveButton);await Wait(()=>audio.Router.ConvertedSamples>24000,10);
            Check(audio.IsRunning&&!audio.Bypass&&conversionOn&&!audio.Router.OriginalMonitor,"Voice Changer On restarts real converted monitoring");
            long before=audio.Router.ConvertedSamples;await Toggle(MonitorEnabled,false);await Task.Delay(900);
            Check(audio.IsRunning&&audio.Router.Monitor==null&&audio.Router.ConvertedSamples>before,"Hear Myself off removes headphones while AI conversion continues");
            await Toggle(MonitorEnabled,true);await Wait(()=>audio.Router.Monitor?.FramesRead>0,8);
            Check(audio.Router.Monitor!=null,"Hear Myself on reconnects real headphones without restarting AI");
            await Toggle(MonitorOriginal,true);Check(audio.Router.OriginalMonitor&&audio.Router.Broadcast==null,"Original comparison remains local");await Toggle(MonitorOriginal,false);
            MonitorVolume.Value=.23;Check(store.Settings.MonitorVolume==.23,"monitor volume control updates its separate saved gain");
            await Press(RecordButton);Check(audio.IsRecording,"Record starts a real converted WAV writer");await Task.Delay(1300);string recorded=lastOutput!;
            await Press(RecordButton);Check(audio.IsRunning&&!audio.IsRecording&&new FileInfo(recorded).Length>44,"Stop Recording finalizes a nonempty file while conversion remains live");
            await Press(PlayResultButton);await Task.Delay(400);Check(player?.PlaybackState==PlaybackState.Playing&&player.GetPosition()>0&&playbackReader?.Length>0,"recorded result playback advances the actual output device position");await Press(StopPreviewButton);
            await Press(ComparisonRecordButton);await Task.Delay(1300);await Press(ComparisonRecordButton);
            using(var a=new AudioFileReader(comparisonOriginal!))using(var b=new AudioFileReader(comparisonConverted!))
                Check(a.Length==b.Length&&a.Length>44,"comparison controls create equal-duration original and converted recordings");
            PlayOriginalComparisonButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(250);
            Check(comparisonPlayer!=null&&audio.IsRunning&&audio.Router.Broadcast==null,"original comparison playback uses headphones while conversion stays live");await Press(StopPreviewButton);
            PlayConvertedComparisonButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(250);
            Check(comparisonPlayer!=null&&audio.IsRunning,"converted comparison playback opens the headphone route");await Press(StopPreviewButton);
            var cable=OutputPicker.Items.OfType<AudioDevice>().FirstOrDefault(d=>d.Name.Contains("CABLE Input",StringComparison.OrdinalIgnoreCase));
            if(cable!=null)
            {
                OutputPicker.SelectedItem=cable;await Toggle(BroadcastEnabled,true);await Wait(()=>audio.Router.Broadcast?.FramesRead>0,8);
                Check(audio.Router.Broadcast!=null&&audio.Router.Monitor!=null,"real virtual output broadcasts independently of headphones");
            }
            else Check(audio.IsRunning&&audio.Router.Monitor!=null,"local converted monitoring works with no VB-CABLE endpoint installed");
            await Press(RecordButton);await Task.Delay(500);string oldSession=audio.SessionId!;
            Check(audio.Router.Monitor?.Underruns==0,"whole-block headphone handoff and jitter cushion prevent route-restoration underruns");
            refreshingVoices=true;LibraryVoiceList.SelectedItem=second;refreshingVoices=false;
            int prompts=0;auditConfirm=_=> { prompts++;return false; };
            await Press(LibraryTestButton);
            Check(prompts==1&&audio.SessionId==oldSession&&audio.IsRecording,"declining Test Voice confirmation preserves the active recording and session");
            auditConfirm=_=> { prompts++;return true; };await Press(LibraryTestButton);
            Check(prompts==2&&audio.IsRunning&&audio.SessionId!=oldSession&&activeVoiceId==second.Id&&!audio.IsRecording&&audio.Router.Broadcast==null,"confirmed Test Voice finishes recording and starts a new private session without broadcasting");
            await Wait(()=>audio.Router.ConvertedSamples>0,10);
            using(var child=Process.GetProcessById(workers["seed"].ProcessId!.Value))child.Kill(true);
            await Wait(()=>!audio.IsRunning&&!handlingFailure&&!sessionChanging,15);
            Check(audio.Router.Broadcast==null&&RecoverOriginalButton.Visibility==Visibility.Visible,"actual worker crash silences virtual output and exposes explicit recovery");
            await Press(RecoverOriginalButton);
            Check(audio.IsRunning&&audio.Bypass&&!conversionOn&&audio.Router.OriginalMonitor&&audio.Router.Broadcast==null,"explicit original recovery is live and local only");
            await Toggle(MonitorEnabled,false);Check(!audio.IsRunning,"Hear Myself off stops the standalone original monitor");
            await Toggle(MonitorEnabled,true);await Task.Delay(300);Check(audio.IsRunning&&audio.Bypass&&audio.Router.Broadcast==null,"Hear Myself alone starts real original monitoring without AI or virtual output");
            await Toggle(MonitorEnabled,false);Check(!audio.IsRunning,"final stop closes microphone capture");
            var finalDiagnostics=JsonSerializer.SerializeToElement(audio.Diagnostics());
            long nativeFrames=finalDiagnostics.GetProperty("native_capture_frames").GetInt64();
            long resampledFrames=finalDiagnostics.GetProperty("resampled_capture_frames").GetInt64();
            Check(Math.Abs(resampledFrames-Math.Round(nativeFrames*48000d/audio.InputNativeRate))<=1,"physical microphone stop flush preserves the native-to-routing sample timeline");
        }
        catch(Exception ex) { failure=ex.ToString();Log("Live workflow test: "+failure); }
        finally
        {
            auditConfirm=null;await StopSessionCore();
            string directory=Path.Combine(store.Root,"artifacts");Directory.CreateDirectory(directory);
            JsonData.Save(Path.Combine(directory,"live-workflow.json"),new {passed=failure==null&&checks.Values.All(x=>x),checks,failure,measured,
                boundaries="Real physical microphone, cached Seed-VC model, named pipes, shared-memory PCM, headphone WASAPI consumption, WAV files, and owned-worker crash. No human listening, acoustic end-to-end latency, or physical unplug test performed."});
        }
    }
}

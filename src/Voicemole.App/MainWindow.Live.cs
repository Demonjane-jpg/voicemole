using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;
using Voicemole.Core;

namespace Voicemole.App;
public partial class MainWindow
{
    private bool sessionChanging,conversionOn,privatePreview,selectingVoice,refreshingVoices,finishingRecording,handlingFailure;
    private string? activeVoiceId,routeError,comparisonOriginal,comparisonConverted;
    private readonly SemaphoreSlim sessionChanges=new(1);
    private Func<string,bool>? auditConfirm=null;
    private Func<string,string,string?>? auditRename=null;
    private Action<Window>? auditDetails=null;
    private WasapiSink? comparisonPlayer;
    private CancellationTokenSource? comparisonPlayback;
    private bool resumeMonitorAfterComparison;
    private bool ConfirmAudio(string message)=>auditConfirm?.Invoke(message)??MessageBox.Show(this,message,"Voicemole",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private async Task ChangeSession(Func<Task> action)
    {
        if(closing)return;
        if(!await sessionChanges.WaitAsync(0)) { Status("An audio change is already in progress.");return; }
        sessionChanging=true;UpdateLiveControls();
        try { await action(); }
        catch(OperationCanceledException) { RestoreRouteSelections();Status("Audio change cancelled."); }
        catch(Exception ex) { RestoreRouteSelections();Log(ex.ToString());Status(ex.Message); }
        finally { sessionChanging=false;sessionChanges.Release();UpdateLiveControls(); }
    }
    private void UpdateSessionControls()
    {
        if(store==null)return;
        bool running=audio.IsRunning,busy=currentJob!=null||cancelling||audio.IsStopping||sessionChanging;
        var voice=VoicePicker.SelectedItem as VoiceProfile;
        bool ready=voice?.References.Count>0&&File.Exists(voice.References[0]);
        StartLiveButton.Content=busy&&sessionChanging?"Voice Changer · Loading…":conversionOn&&running?"Voice Changer · On":"Voice Changer · Off";
        StartLiveButton.IsEnabled=!busy&&(conversionOn||MicrophonePicker.SelectedItem is AudioDevice&&(BypassEnabled.IsChecked==true||ready));
        StopLiveButton.Visibility=privatePreview?Visibility.Visible:Visibility.Collapsed;
        StopLiveButton.IsEnabled=!audio.IsStopping;
        RecordButton.Content=audio.IsRecording?"Stop Recording":"Record";
        RecordButton.IsEnabled=running&&conversionOn&&!busy&&!finishingRecording;
        ComparisonRecordButton.Content=audio.IsComparing?"Finish comparison":"Record comparison";
        ComparisonRecordButton.IsEnabled=running&&conversionOn&&!audio.Bypass&&!busy&&!finishingRecording;
        MicrophonePicker.IsEnabled=!running&&!busy;
        OutputPicker.IsEnabled=MonitorPicker.IsEnabled=!busy;
        MonitorEnabled.IsEnabled=MonitorOriginal.IsEnabled=BroadcastEnabled.IsEnabled=!busy;
        FastMode.IsEnabled=BypassEnabled.IsEnabled=!running&&!busy;
        VoicePicker.IsEnabled=!busy;
        PlayOriginalComparisonButton.IsEnabled=comparisonOriginal!=null&&File.Exists(comparisonOriginal)&&!audio.IsComparing&&!finishingRecording;
        PlayConvertedComparisonButton.IsEnabled=comparisonConverted!=null&&File.Exists(comparisonConverted)&&!audio.IsComparing&&!finishingRecording;
        LiveStateText.Text=handlingFailure?"Failed · virtual output silenced":busy?"Working · audio transition in progress":running?
            $"{(privatePreview?"Private Test":conversionOn?audio.Bypass?"Explicit original bypass":"Voice Changer On":"Original monitor")}{(audio.Muted?" · muted":"")} · {(audio.Router.Broadcast!=null?"virtual output enabled":"broadcast off")}":
            audio.LastError!=null?"Failed · choose Retry by turning Voice Changer on, or Monitor Original Locally":"Off · headphone testing needs no virtual microphone";
        RecoverOriginalButton.Visibility=audio.LastError!=null&&!running?Visibility.Visible:Visibility.Collapsed;
        bool hasResult=lastOutput!=null&&File.Exists(lastOutput)&&!audio.IsRecording;
        if(hasResult)RefreshPreview(lastOutput!);
        PlayResultButton.IsEnabled=ListenResultButton.IsEnabled=ExportResultButton.IsEnabled=SaveWavMenuButton.IsEnabled=hasResult;
        PlayTtsButton.IsEnabled=StopTtsButton.IsEnabled=ExportTtsButton.IsEnabled=hasResult;
        PlayTtsButton.Content=playbackStatus==PlaybackStatus.Paused?"Resume":"Play / Pause";
        StopPreviewButton.IsEnabled=player!=null||comparisonPlayer!=null;
        OpenComparisonButton.IsEnabled=lastComparison!=null&&File.Exists(lastComparison);
        ResearchSourcesButton.IsEnabled=lastResearchData!=null&&File.Exists(lastResearchData)&&!running&&!busy;
        TrainTtsButton.IsEnabled=!running&&!busy;
        CancelJobButton.Visibility=currentJob!=null?Visibility.Visible:Visibility.Collapsed;
    }
    private void UpdateAudioActivity()
    {
        InputMeter.Value=audio.IsRunning?audio.MicPeak:0;
        SignalText.Text=!audio.IsRunning?"Microphone · off":audio.CaptureAgeMs>500?"Microphone · waiting for samples":$"Microphone · {(audio.MicPeak>.0001?"audio":"silence")} {Db(audio.MicPeak):F1} dBFS";
        ProcessingStateText.Text=!conversionOn?audio.IsRunning?"AI · off (original local monitoring)":"AI · off":!audio.IsRunning?"AI · loading / stopped":audio.Bypass?"AI · explicit bypass":audio.Router.ConvertedSamples==0?"AI · waiting for first converted block":
            $"AI · {(audio.ProcessingAgeMs>Math.Max(1500,audio.LiveBlockMs*3)?"waiting":"converted blocks received")} · {audio.InferenceMs:F0} ms inference";
        var headphones=audio.Router.Monitor??comparisonPlayer;var broadcast=audio.Router.Broadcast;
        OutputMeter.Value=headphones is {LastReadAgeMs:<500}?headphones.Peak:0;
        static string Activity(ILiveAudioSink? sink)=>sink==null?"off":sink is WasapiSink { IsFailed:true }?"device failed":sink.FramesRead==0?"waiting for audio":sink.LastReadAgeMs>500?"waiting / device stopped":sink.Peak>.0001?$"audio {Db(sink.Peak):F1} dBFS":"streaming silence";
        OutputText.Text=$"Headphones · {Activity(headphones)} · {(comparisonPlayer!=null?"comparison playback":audio.Router.OriginalMonitor?"original":"converted")}";
        BroadcastStateText.Text=$"Virtual microphone · {Activity(broadcast)} · Discord selection unverified";
        ClippingText.Text=audio.InputClips>0?$"Input clipping: {audio.InputClips:N0} samples. Lower microphone/interface gain; limiting cannot restore them.":routeError??"";
        ClippingText.Visibility=ClippingText.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        double backlog=Math.Max(0,audio.InputQueueMs-audio.LiveBlockMs);
        double nominal=audio.LiveBlockMs+audio.ContextMs+audio.InferenceP95Ms+backlog+audio.OutputQueueMs+35;
        LatencyText.Text=$"End-to-end: not measured. Nominal pipeline budget ≈ {nominal:F0} ms (estimate only).\nCapture callback CPU p95 {audio.CaptureP95Ms:F2} ms · inference p95 {audio.InferenceP95Ms:F0} ms · input queue {audio.InputQueueMs:F0} ms · headphone queue {headphones?.QueueMs??0:F0} ms.\nConfigured block {audio.LiveBlockMs:F0} ms; alignment/lookahead budget {audio.ContextMs:F0} ms (40 overlap + up to 20 search + 40 right context). Retained 2.5 s history is excluded. Device requests: capture 10 ms / render 20 ms; limiter 5 ms.\nUnderruns: headphones {headphones?.Underruns??0}, virtual {broadcast?.Underruns??0}. Use Voice Covers → Measure routing delay for loopback evidence; converted-signal correlation can be unreliable.";
        if(audio.Bypass)LatencyText.Text=$"Original monitoring: no AI block or model context. Capture/resampling CPU p95 {audio.CaptureP95Ms:F2} ms. Requested capture 10 ms / render 20 ms; limiter 5 ms; short-packet startup priming up to 10 ms. End-to-end latency has not been measured.";
        if(!audio.Bypass)LatencyText.Text+=$"\nModel alignment currently {audio.ModelSignalDelayMs:F1} ms (80–100 ms); block fill varies from 0 to {audio.LiveBlockMs:F0} ms. Queue backlog excludes block fill already counted above. Startup cushion: 40 ms. These are component estimates, not a measured end-to-end result.";
        LatencyText.Text+=$"\nOutput DSP/enqueue CPU p95 {audio.DeliveryP95Ms:F2} ms; device playback timing still requires loopback measurement.";
        LatencyText.Text+=$"\nMicrophone native rate {audio.InputNativeRate:N0} Hz / {audio.InputChannels} channel(s); routing at 48,000 Hz does not add source detail.";
    }
    private void ValidateLiveVoice(VoiceProfile voice)
    {
        if(!voice.Capabilities.Contains("conversion"))throw new InvalidOperationException("This voice supports TTS only. Choose a conversion-compatible voice in the library.");
        if(voice.References.Count==0||!File.Exists(voice.References[0]))throw new InvalidOperationException("Add a local reference to this voice before testing it.");
        if(!File.Exists(store.Resolve(store.Settings.PythonSeed)))throw new InvalidOperationException("Conversion runtime missing. Open Settings and run Setup Seed first.");
        string? checkpoint=FastMode.IsChecked==true?voice.FastConversionCheckpoint:voice.ConversionCheckpoint;
        if(checkpoint!=null&&!File.Exists(store.Resolve(checkpoint)))throw new InvalidOperationException("Selected conversion checkpoint is missing. Restore it or explicitly choose another checkpoint in Voice Settings.");
    }
    private AudioDevice RequireMicrophone()
    {
        if(MicrophonePicker.SelectedItem is not AudioDevice mic)throw new InvalidOperationException("Choose a microphone first.");
        if(mic.IsVirtual)throw new InvalidOperationException("Choose your physical microphone, not a virtual/loopback input, to prevent a feedback loop.");
        return mic;
    }
    private AudioDevice RequireVirtualOutput()
    {
        if(OutputPicker.SelectedItem is not AudioDevice output)throw new InvalidOperationException("Choose a CABLE Input virtual playback endpoint. Local testing does not require it.");
        var recording=VirtualCableRoutes.RecordingFor(output,AudioService.Devices(NAudio.CoreAudioApi.DataFlow.Capture));
        if(recording==null)throw new InvalidOperationException("No matching virtual recording endpoint for this selection. Install/enable VB-CABLE and select its CABLE Input playback endpoint. Your headphones remain a separate local route.");
        store.Settings.VirtualMicInputId=recording.Id;return output;
    }
    private AudioDevice RequireHeadphones()
    {
        if(MonitorPicker.SelectedItem is not AudioDevice device) { LivePerformanceExpander.IsExpanded=true;throw new InvalidOperationException("Select your headphones above. A virtual microphone is not required."); }
        if(device.IsVirtual)throw new InvalidOperationException("Choose physical headphones for monitoring, not a virtual audio cable.");
        if(!device.IsHeadphones&&!store.Settings.ConfirmedHeadphones.Contains(device.Id))
        {
            if(!ConfirmAudio($"Monitoring device: {device.Name}\n\nConfirm headphones are connected to this output. Speakers can feed your microphone and cause feedback. Use this output for headphone monitoring?"))throw new OperationCanceledException();
            store.Settings.ConfirmedHeadphones.Add(device.Id);store.Save();
        }
        return device;
    }
    private async Task StartSessionCore(bool originalOnly)
    {
        var mic=RequireMicrophone();var voice=VoicePicker.SelectedItem as VoiceProfile;
        if(!originalOnly&&BypassEnabled.IsChecked!=true) { voice=Voice();ValidateLiveVoice(voice); }
        string? monitor=MonitorEnabled.IsChecked==true?RequireHeadphones().Id:null;
        string? broadcast=!originalOnly&&BroadcastEnabled.IsChecked==true?RequireVirtualOutput().Id:null;
        if(!originalOnly&&BroadcastEnabled.IsChecked==true&&broadcast==null)throw new InvalidOperationException("Choose the optional virtual microphone output, or turn Send to Virtual Microphone off.");
        if(originalOnly)BroadcastEnabled.IsChecked=false;
        await Run(async ct=>
        {
            audio.Bypass=originalOnly||BypassEnabled.IsChecked==true;
            WorkerClient? model=null;if(!audio.Bypass) { await ReleaseGpu("seed");model=await Worker("seed",ct); }
            audio.Router.SetOriginal(originalOnly||MonitorOriginal.IsChecked==true);audio.SetMonitorVolume(MonitorVolume.Value);
            Status(originalOnly?"Starting live original microphone monitoring…":"Loading voice and warming conversion before microphone capture…");
            await audio.StartAsync(mic.Id,broadcast,monitor,model,voice,FastMode.IsChecked==true,(int)DiffusionSteps.Value,ct);
            conversionOn=!originalOnly;activeVoiceId=voice?.Id;routeError=null;
            Status(originalOnly?"Original microphone is live in your headphones only.":privatePreview?"Private Test ready. Speak now; broadcasting is off.":"Voice Changer ready. Speak now.");
        });
        if(!audio.IsRunning) { privatePreview=false;BroadcastEnabled.IsChecked=false; }
        SaveMonitorPreferences();
        if(audio.IsRunning&&!audio.Bypass&&LiveAccuracyEnabled.IsChecked==true)_=StartAccuracy();
    }
    private async Task ToggleConversion()
    {
        if(currentJob!=null||cancelling) { Status("Finish or cancel the current job first.");return; }
        bool turnOff=conversionOn&&audio.IsRunning;
        if(audio.IsRunning)await StopSessionCore();
        if(turnOff) { privatePreview=false;BroadcastEnabled.IsChecked=false;if(MonitorEnabled.IsChecked==true)await StartSessionCore(true); }
        else await StartSessionCore(false);
    }
    private async Task StopSessionCore()
    {
        StopAccuracy();
        StopComparisonPlayback(false);
        if(audio.IsRunning||audio.IsStopping)
        {
            Log("Audio session diagnostics: "+JsonSerializer.Serialize(audio.Diagnostics()));
            try { await audio.StopAsync(); }catch(Exception ex) { audio.Muted=true;Log(ex.ToString());Status("Audio cleanup failed: "+ex.Message); }
        }
        conversionOn=false;activeVoiceId=null;
        if(comparisonConverted!=null&&File.Exists(comparisonConverted)&&comparisonOriginal!=null&&File.Exists(comparisonOriginal))SaveComparisonReport();
        UpdateLiveControls();
    }
    private async Task HandleAudioFailure(string message)
    {
        if(handlingFailure)return;handlingFailure=true;
        // Router.Fail runs synchronously in the audio/worker callback before this UI recovery.
        audio.Router.Fail();BroadcastEnabled.IsChecked=false;
        try
        {
            await sessionChanges.WaitAsync();sessionChanging=true;
            try { if(audio.IsRunning)audio.ConfigureBroadcast(null);await StopSessionCore();MonitorEnabled.IsChecked=false;privatePreview=false; }
            finally { sessionChanging=false;sessionChanges.Release(); }
            Log("Audio failure: "+message);Status("Conversion stopped; virtual microphone silenced. "+message+" Retry Voice Changer or explicitly Monitor Original Locally.");
        }
        finally { handlingFailure=false;UpdateLiveControls(); }
    }
    private async void HearMyselfClick(object sender,RoutedEventArgs e)=>await ChangeSession(async()=>
    {
        if(MonitorEnabled.IsChecked==true)
        {
            if(audio.IsRunning)audio.ConfigureMonitor(RequireHeadphones().Id,!conversionOn||MonitorOriginal.IsChecked==true,MonitorVolume.Value);
            else await StartSessionCore(!conversionOn);
        }
        else if(audio.IsRunning)
        {
            audio.ConfigureMonitor(null,MonitorOriginal.IsChecked==true,MonitorVolume.Value);
            if(!conversionOn)await StopSessionCore();
        }
        SaveMonitorPreferences();
    });
    private void MonitorSourceClick(object sender,RoutedEventArgs e)
    { audio.Router.SetOriginal(!conversionOn||MonitorOriginal.IsChecked==true);SaveMonitorPreferences(); }
    private void MonitorVolumeChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    { if(store==null||initializing||refreshingDevices)return;audio.SetMonitorVolume(e.NewValue);if(comparisonPlayer!=null)comparisonPlayer.Volume=(float)e.NewValue;SaveMonitorPreferences(); }
    private void SaveMonitorPreferences()
    {
        if(store==null)return;
        try
        {
        store.Settings.Monitoring=MonitorEnabled.IsChecked==true;store.Settings.MonitorOriginal=MonitorOriginal.IsChecked==true;
        store.Settings.MonitorVolume=MonitorVolume.Value;store.Settings.FastConversion=FastMode.IsChecked==true;
        store.Settings.MicrophoneId=(MicrophonePicker.SelectedItem as AudioDevice)?.Id;store.Settings.MonitorId=(MonitorPicker.SelectedItem as AudioDevice)?.Id;
        store.Settings.OutputId=(OutputPicker.SelectedItem as AudioDevice)?.Id;store.Save();
        }
        catch(Exception ex) { Status("Could not save audio preferences: "+ex.Message); }
    }
    private void RestoreRouteSelections()
    {
        if(!audio.IsRunning) { MonitorEnabled.IsChecked=false;BroadcastEnabled.IsChecked=false;return; }
        refreshingDevices=true;
        try
        {
            MonitorEnabled.IsChecked=audio.Router.Monitor!=null;BroadcastEnabled.IsChecked=audio.Router.Broadcast!=null;
            if(audio.Router.Monitor is { } monitor)MonitorPicker.SelectedItem=MonitorPicker.Items.OfType<AudioDevice>().FirstOrDefault(d=>d.Id==monitor.DeviceId);
            if(audio.Router.Broadcast is { } broadcast)OutputPicker.SelectedItem=OutputPicker.Items.OfType<AudioDevice>().FirstOrDefault(d=>d.Id==broadcast.DeviceId);
        }
        finally { refreshingDevices=false; }
    }
    private async void BroadcastClick(object sender,RoutedEventArgs e)=>await ChangeSession(async()=>
    {
        if(BroadcastEnabled.IsChecked!=true) { audio.ConfigureBroadcast(null);privatePreview=false;return; }
        if(!audio.IsRunning||!conversionOn) { BroadcastEnabled.IsChecked=false;Status("Start Voice Changer before enabling virtual microphone output.");return; }
        if(OutputPicker.SelectedItem is not AudioDevice output) { BroadcastEnabled.IsChecked=false;throw new InvalidOperationException("Choose a virtual output first. Local testing works without one."); }
        try { audio.ConfigureBroadcast(RequireVirtualOutput().Id);privatePreview=false;SaveMonitorPreferences(); }
        catch { BroadcastEnabled.IsChecked=false;throw; }
        await Task.CompletedTask;
    });
    private async void RecoverOriginalClick(object sender,RoutedEventArgs e)=>await ChangeSession(async()=>
    { await StopSessionCore();BroadcastEnabled.IsChecked=false;MonitorEnabled.IsChecked=true;MonitorOriginal.IsChecked=true;privatePreview=false;await StartSessionCore(true); });
    private async void RefreshAudioDevicesClick(object sender,RoutedEventArgs e)=>await ChangeSession(async()=>
    { if(audio.IsRunning) { Status("Turn Voice Changer and Hear Myself off before refreshing disconnected devices.");return; }RefreshDevices();await Task.CompletedTask; });
    private void SaveDiagnosticsClick(object sender,RoutedEventArgs e)
    {
        try { string folder=Path.Combine(store.Data,"diagnostics");Directory.CreateDirectory(folder);string path=Path.Combine(folder,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".json");
            var report=JsonSerializer.SerializeToNode(audio.Diagnostics())!.AsObject();report["live_accuracy_feedback"]=JsonSerializer.SerializeToNode(accuracyFeedback.ToArray());JsonData.Save(path,report);Status("Saved counters and opted-in accuracy feedback (no audio): "+path); }
        catch(Exception ex) { Status(ex.Message); }
    }
    private async Task ChangeRecording(bool comparison)
    {
        if(finishingRecording||sessionChanging||currentJob!=null||audio.IsStopping)return;
        if(!audio.IsRunning||!conversionOn) { Status("Start live Voice Changer first.");return; }
        finishingRecording=true;UpdateLiveControls();
        try
        {
            if(comparison?audio.IsComparing:audio.IsRecording)
            {
                Status("Finishing captured audio; live conversion continues…");await audio.FinishRecordingAsync(comparison);
                if(audio.LastError!=null)throw new InvalidOperationException("Audio failed; the saved recording may be incomplete. "+audio.LastError);
                if(comparison) { SaveComparisonReport();ComparisonStatusText.Text="Comparison ready. Listen to the original and converted tracks through headphones."; }
                Status("Recording saved with pending captured speech. Live conversion continues.");return;
            }
            string directory=Path.Combine(store.Data,comparison?"comparisons":"recordings");Directory.CreateDirectory(directory);
            string prefix=Path.Combine(directory,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")[..8]);
            if(comparison)
            {
                comparisonOriginal=prefix+"-original.wav";comparisonConverted=prefix+"-converted.wav";
                audio.Router.BeginRecording(comparisonConverted,comparisonOriginal);
                ComparisonStatusText.Text="Recording both tracks. Speak a short phrase; finish after the final word and breath.";
            }
            else { lastOutput=prefix+".wav";audio.SetRecording(lastOutput); }
            Status(comparison?"Speak a short phrase, then click Finish comparison.":"Recording converted audio locally.");
        }
        catch(Exception ex) { Log(ex.ToString());Status("Recording: "+ex.Message); }
        finally { finishingRecording=false;UpdateLiveControls(); }
    }
    private async void ComparisonRecordClick(object sender,RoutedEventArgs e)=>await ChangeRecording(true);
    private void SaveComparisonReport()
    {
        if(comparisonOriginal==null||comparisonConverted==null)return;
        string report=Path.ChangeExtension(comparisonConverted,"json");
        if(File.Exists(report))return; // Do not relabel an older partial comparison after a successful recovery.
        JsonData.Save(report,new { original=comparisonOriginal,converted=comparisonConverted,diagnostics=audio.Diagnostics(),
            alignment="Same captured interval; nominal model context alignment. SOLA/model alignment varies; not an end-to-end latency measurement.",
            complete=audio.LastError==null,hardware_listening_verified=false });
    }
    private async void PlayOriginalComparisonClick(object sender,RoutedEventArgs e)=>await PlayComparison(comparisonOriginal);
    private async void PlayConvertedComparisonClick(object sender,RoutedEventArgs e)=>await PlayComparison(comparisonConverted);
    private async Task PlayComparison(string? path)
    {
        if(path==null||!File.Exists(path)||audio.IsComparing||sessionChanging)return;
        CancellationTokenSource? ownedPlayback=null;
        try
        {
            var device=RequireHeadphones();StopComparisonPlayback(false);
            resumeMonitorAfterComparison=MonitorEnabled.IsChecked==true&&audio.IsRunning;
            if(resumeMonitorAfterComparison)audio.ConfigureMonitor(null,audio.Router.OriginalMonitor,MonitorVolume.Value);
            comparisonPlayback=ownedPlayback=new();var token=ownedPlayback.Token;
            using var reader=new AudioFileReader(path);float scale=1;
            if(MatchComparisonLevel.IsChecked==true)
            {
                double Rms(string file) { using var r=new AudioFileReader(file);var b=new float[8192];double sum=0;long n=0;int count;while((count=r.Read(b,0,b.Length))>0) { for(int i=0;i<count;i++)sum+=b[i]*b[i];n+=count; }return Math.Sqrt(sum/Math.Max(1,n)); }
                double source=Rms(path),a=Rms(comparisonOriginal!),b=Rms(comparisonConverted!);
                // Attenuate the louder track; never boost quiet speech into clipping.
                scale=(float)Math.Min(1,Math.Min(a,b)/Math.Max(source,1e-9));
            }
            using var sink=new WasapiSink(device.Id,(float)MonitorVolume.Value,error=>Dispatcher.BeginInvoke(()=>Status(error)));
            comparisonPlayer=sink;
            var limiter=new AudioProcessor();
            var samples=new float[4800];int read;
            while(!token.IsCancellationRequested&&(read=reader.Read(samples,0,samples.Length))>0)
            {
                var part=samples.AsSpan(0,read).ToArray();for(int i=0;i<part.Length;i++)part[i]*=scale;
                limiter.Process(part);
                while(sink.QueueMs>100)await Task.Delay(10,token);
                token.ThrowIfCancellationRequested();sink.Write(part);
            }
            token.ThrowIfCancellationRequested();sink.Write(limiter.Flush());
            while(sink.QueueMs>0)await Task.Delay(20,token);
            await Task.Delay(35,token);
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { Status("Comparison playback: "+ex.Message); }
        finally { if(ReferenceEquals(comparisonPlayback,ownedPlayback))StopComparisonPlayback(true);ownedPlayback?.Dispose(); }
    }
    private void StopComparisonPlayback(bool restore)
    {
        var pending=comparisonPlayback;comparisonPlayback=null;pending?.Cancel();comparisonPlayer?.Dispose();comparisonPlayer=null;
        if(restore&&resumeMonitorAfterComparison&&audio.IsRunning&&MonitorEnabled.IsChecked==true&&MonitorPicker.SelectedItem is AudioDevice device)
        { try { audio.ConfigureMonitor(device.Id,audio.Router.OriginalMonitor,MonitorVolume.Value); }catch(Exception ex) { Status(ex.Message); } }
        resumeMonitorAfterComparison=false;
    }
    private void RefreshVoiceCollection(string? selected=null)
    {
        if(store==null||refreshingVoices)return;
        selected??=(VoicePicker.SelectedItem as VoiceProfile)?.Id;
        refreshingVoices=true;selectingVoice=true;
        try
        {
            var order=store.Voices.Select((v,i)=>(v,i)).OrderByDescending(x=>x.v.Favorite);
            var voices=store.Settings.VoiceSort=="library"?order.ThenBy(x=>x.i).Select(x=>x.v).ToList():order.ThenBy(x=>x.v.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.i).Select(x=>x.v).ToList();
            VoicePicker.ItemsSource=voices;LibraryVoiceList.ItemsSource=voices;
            var voice=voices.FirstOrDefault(v=>v.Id==selected)??voices.FirstOrDefault();VoicePicker.SelectedItem=voice;LibraryVoiceList.SelectedItem=voice;
            // WPF can preserve selection by object identity when ItemsSource changes.
            // Refresh details even when no SelectionChanged event was raised.
            if(voice!=null)VoiceChanged(VoicePicker,new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,Array.Empty<object>(),new[]{voice}));
            else { VoiceName.Text=ReferenceTranscript.Text=ProvenanceText.Text=DatasetId.Text="";ReferenceList.ItemsSource=Array.Empty<VoiceReferenceMetadata>();VoiceHint.Text="Add a reference to begin."; }
            FavoriteVoiceButton.ToolTip=voice?.Favorite==true?"Remove from Favorites":"Add to Favorites";
        }
        finally { refreshingVoices=false;selectingVoice=false; }
    }
    private void LibrarySortChanged(object sender,SelectionChangedEventArgs e)
    { if(store==null||initializing||refreshingDevices||refreshingVoices)return;try { store.Settings.VoiceSort=LibrarySortPicker.SelectedIndex==1?"library":"name";store.Save();RefreshVoices(); }catch(Exception ex) { Status(ex.Message); } }
    private void LibraryVoiceChanged(object sender,SelectionChangedEventArgs e)
    { if(!refreshingVoices&&!audio.IsRunning&&currentJob==null&&LibraryVoiceList.SelectedItem is VoiceProfile voice)VoicePicker.SelectedItem=voice; }
    private VoiceProfile LibraryVoice()=>LibraryVoiceList.SelectedItem as VoiceProfile??Voice(false);
    private async void LibraryUseClick(object sender,RoutedEventArgs e) { try { await UseVoice(LibraryVoice(),false); }catch(Exception ex) { Status(ex.Message); } }
    private async void LibraryTestClick(object sender,RoutedEventArgs e) { try { await UseVoice(LibraryVoice(),true); }catch(Exception ex) { Status(ex.Message); } }
    private async Task UseVoice(VoiceProfile voice,bool test)=>await ChangeSession(async()=>
    {
        if(currentJob!=null||cancelling) { Status("Finish or cancel the current job before testing a voice.");return; }
        if(test||conversionOn&&!audio.Bypass) { ValidateLiveVoice(voice);RequireMicrophone();if(test)RequireHeadphones(); }
        if(test&&privatePreview&&activeVoiceId==voice.Id&&audio.IsRunning) { Screens.SelectedIndex=0;return; }
        bool wasRunning=audio.IsRunning,wasConversion=conversionOn,wasBroadcast=audio.Router.Broadcast!=null;
        if(wasRunning&&(wasBroadcast||audio.IsRecording||audio.IsComparing)&&!ConfirmAudio(test?
            "Test Voice will interrupt your active broadcast/recording. Broadcasting will be silenced, recordings safely finalized, then the selected voice will play privately in headphones. Broadcasting stays off afterward. Continue?":
            "Switching voice will briefly silence output and finalize any recording. Continue?"))return;
        if(wasRunning)
        {
            // Clear queued broadcasts before draining old model audio into the recording.
            audio.ConfigureBroadcast(null);BroadcastEnabled.IsChecked=false;await StopSessionCore();
        }
        selectingVoice=true;VoicePicker.SelectedItem=voice;selectingVoice=false;
        refreshingVoices=true;LibraryVoiceList.SelectedItem=voice;refreshingVoices=false;
        if(test)
        {
            BypassEnabled.IsChecked=false;BroadcastEnabled.IsChecked=false;MonitorEnabled.IsChecked=true;MonitorOriginal.IsChecked=false;
            privatePreview=true;Screens.SelectedIndex=0;await StartSessionCore(false);
        }
        else if(wasRunning)
        {
            privatePreview=false;BroadcastEnabled.IsChecked=wasBroadcast;await StartSessionCore(!wasConversion);
        }
        else Status("Selected voice: "+voice.Name);
    });
    private void ToggleFavorite(VoiceProfile voice) { voice.Favorite=!voice.Favorite;store.Save();RefreshVoices((VoicePicker.SelectedItem as VoiceProfile)?.Id); }
    private void LibraryActionsClick(object sender,RoutedEventArgs e)=>ShowVoiceMenu(LibraryVoice(),sender as FrameworkElement);
    private void LibraryRightClick(object sender,MouseButtonEventArgs e)
    {
        var item=ItemsControl.ContainerFromElement(LibraryVoiceList,e.OriginalSource as DependencyObject) as ListBoxItem;
        if(item?.Content is not VoiceProfile voice)return;
        refreshingVoices=true;LibraryVoiceList.SelectedItem=voice;refreshingVoices=false;
        ShowVoiceMenu(voice,item);e.Handled=true;
    }
    private void ShowVoiceMenu(VoiceProfile voice,FrameworkElement? target)
    {
        var menu=new ContextMenu { PlacementTarget=target };
        if(target!=null)target.ContextMenu=menu;
        void Add(string label,Func<Task> action)
        { var item=new MenuItem { Header=label };item.Click+=async(_,_)=> { try { await action(); }catch(Exception ex) { Status(ex.Message); } };menu.Items.Add(item); }
        Add("Use This Voice",()=>UseVoice(voice,false));Add(voice.Favorite?"Remove from Favorites":"Add to Favorites",()=> { ToggleFavorite(voice);return Task.CompletedTask; });
        Add("Rename",()=> { RenameVoice(voice);return Task.CompletedTask; });Add("Test Voice",()=>UseVoice(voice,true));
        Add("View Voice Files",()=> { ShowVoiceFiles(voice);return Task.CompletedTask; });
        Add("Voice Settings",()=> { if(audio.IsRunning) { Status("Stop audio before editing voice references and checkpoints.");return Task.CompletedTask; }VoicePicker.SelectedItem=voice;Screens.SelectedIndex=3;VoiceName.Focus();return Task.CompletedTask; });
        var improvement=new MenuItem { Header="Improve Voice" };
        improvement.SubmenuOpened+=(_,e)=>
        {
            if(!ReferenceEquals(e.OriginalSource,improvement))return;
            if(audio.IsRunning||currentJob!=null)return;
            VoicePicker.SelectedItem=voice;improvement.Items.Clear();
            var actions=ImprovementMenu();
            while(actions.Items.Count>0) { var item=actions.Items[0];actions.Items.RemoveAt(0);improvement.Items.Add(item); }
        };
        menu.Items.Add(improvement);
        menu.Items.Add(new Separator());Add("Delete Voice",()=>DeleteVoice(voice));menu.IsOpen=true;
    }
    private void RenameVoice(VoiceProfile voice)
    {
        if(currentJob!=null) { Status("Finish the current job before renaming.");return; }
        string? name;
        if(auditRename!=null)name=auditRename("Rename voice",voice.Name);
        else
        {
            var dialog=new Window { Owner=this,Title="Rename voice",Width=420,Height=190,WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false };
            ThemeOwnedWindow(dialog);
            var panel=new StackPanel { Margin=new Thickness(16) };var input=new TextBox { Text=voice.Name,MaxLength=128 };var save=new Button { Content="Save name",IsDefault=true };var cancel=new Button { Content="Cancel",IsCancel=true };
            panel.Children.Add(new TextBlock { Text="Voice name" });panel.Children.Add(input);var row=new WrapPanel();row.Children.Add(save);row.Children.Add(cancel);panel.Children.Add(row);dialog.Content=panel;
            save.Click+=(_,_)=> { if(!string.IsNullOrWhiteSpace(input.Text))dialog.DialogResult=true; };dialog.Loaded+=(_,_)=> { input.Focus();input.SelectAll(); };
            name=dialog.ShowDialog()==true?input.Text:null;
        }
        if(string.IsNullOrWhiteSpace(name))return;voice.Name=name.Trim()[..Math.Min(name.Trim().Length,128)];store.Save();RefreshVoices((VoicePicker.SelectedItem as VoiceProfile)?.Id);
    }
    private async Task DeleteVoice(VoiceProfile voice)=>await ChangeSession(async()=>
    {
        if(currentJob!=null) { Status("Finish the current job before deleting a voice.");return; }
        if(!ConfirmAudio($"Delete '{voice.Name}' from the library?\n\nAny session using it will stop. Original recordings, datasets, checkpoints, and exports will be retained."))return;
        if(activeVoiceId==voice.Id) { audio.ConfigureBroadcast(null);BroadcastEnabled.IsChecked=false;await StopSessionCore();privatePreview=false; }
        store.Voices.Remove(voice);store.Save();RefreshVoices();Status("Voice removed from the library. Its source audio, training data, checkpoints, and exports were retained.");
    });
    private void ShowVoiceFiles(VoiceProfile voice)
    {
        var paths=voice.References.Concat(voice.BreathClips).Concat(new[]{voice.ConversionCheckpoint,voice.ConversionConfig,voice.FastConversionCheckpoint,voice.FastConversionConfig,voice.TtsCheckpoint,voice.TtsAdapter})
            .Where(p=>!string.IsNullOrWhiteSpace(p)).Select(p=>store.Resolve(p!)).ToList();
        if(voice.DatasetId!=null)paths.Add(Path.Combine(store.Data,"datasets",voice.DatasetId));
        var list=new ListBox { ItemsSource=paths.Distinct().ToList(),MinHeight=100 };
        var open=new Button { Content="Open selected location",HorizontalAlignment=HorizontalAlignment.Left };
        var panel=new DockPanel { Margin=new Thickness(14) };DockPanel.SetDock(open,Dock.Bottom);panel.Children.Add(open);panel.Children.Add(list);
        var dialog=new Window { Owner=this,Title=voice.Name+" · Voice Files",Content=panel,Width=760,Height=400,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false };
        ThemeOwnedWindow(dialog);
        open.Click+=(_,_)=> { if(list.SelectedItem is string path) { if(Directory.Exists(path))Open(path);else if(File.Exists(path))Open(Path.GetDirectoryName(path)!);else Status("File is missing: "+path); } };
        if(auditDetails!=null)auditDetails(dialog);else dialog.ShowDialog();
    }
    private static void ThemeOwnedWindow(Window window)
    {
        window.SetResourceReference(Control.BackgroundProperty,"PanelBrush");window.SetResourceReference(Control.ForegroundProperty,"InkBrush");
        window.FontFamily=new FontFamily("Segoe UI");window.FontSize=13;window.UseLayoutRounding=true;window.SnapsToDevicePixels=true;
        window.SourceInitialized+=(_,_)=>ThemeManager.ApplyWindowChrome(window);
    }
}

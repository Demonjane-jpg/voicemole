using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Voicemole.Core;

namespace Voicemole.App;

public partial class MainWindow : Window
{
    private LibraryStore store = null!;
    private readonly AudioService audio = new();
    private readonly Dictionary<string, WorkerClient> workers = [];
    private CancellationTokenSource? currentJob;
    private Process? researchProcess;
    private WasapiOut? player;
    private MMDevice? playbackDevice;
    private AudioFileReader? playbackReader;
    private string? playbackPath;
    private PlaybackStatus playbackStatus=PlaybackStatus.Stopped;
    private bool playbackStopping;
    private readonly DispatcherTimer meters = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string? lastOutput, lastResearch, lastResearchData, lastComparison;
    private JsonElement? lastTraining;
    private bool initializing = true, closing, closed, cancelling, researchStarting, refreshingDevices;
    private double inferenceMs, algorithmMs, queueMs;
    public MainWindow()
    {
        InitializeComponent();
        InitializeImprovementActions();
        PreviewSignal.SeekRequested+=seconds=>
        {
            if(playbackReader==null)return;
            try { playbackReader.CurrentTime=TimeSpan.FromSeconds(Math.Clamp(seconds,0,playbackReader.TotalTime.TotalSeconds)); }
            catch(Exception ex) { Status("Could not seek in the current audio: "+ex.Message); }
        };
        string root = FindRoot(); store = new LibraryStore(root);
        ApplyTheme(store.Settings.Theme, false);
        RefreshVoices(store.Settings.SelectedVoiceId); RefreshDevices(); RefreshSetup();
        Screens.SelectedIndex = 0;
        Screens.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, Screens)) UpdateNavigation(); };
        audio.Failed += message => Dispatcher.BeginInvoke(async () => { await HandleAudioFailure(message); });
        audio.RouteFailed += message => Dispatcher.BeginInvoke(() => { Log(message); routeError=message; Status(message); });
        meters.Tick += (_, _) =>
        {
            MuteButton.Content = audio.Muted ? "Unmute" : "Mute";
            UpdateLiveControls();
            double duration=PreviewSignal.DurationSeconds;
            double position=playbackReader?.CurrentTime.TotalSeconds ?? 0;
            PreviewSignal.Position=duration>0?Math.Clamp(position/duration,0,1):0;
            static string Clock(double seconds)=>TimeSpan.FromSeconds(Math.Max(0,seconds)).ToString(seconds>=3600?@"h\:mm\:ss":@"mm\:ss");
            PreviewTime.Text=$"{Clock(position)} / {Clock(duration)}";
            UpdateAudioActivity();
            PlayTtsButton.Content=playbackStatus==PlaybackStatus.Paused?"Resume":"Play / Pause";
            StopTtsButton.IsEnabled=PlayTtsButton.IsEnabled=lastOutput!=null&&File.Exists(lastOutput)&&!audio.IsRecording;
            ExportTtsButton.IsEnabled=lastOutput!=null&&File.Exists(lastOutput)&&!audio.IsRecording;
        };
        meters.Start(); SourceInitialized += RegisterHotkeys;
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        Loaded += async (_, _) =>
        {
            RegisterHotkeys(this,EventArgs.Empty);
            var options = Environment.GetCommandLineArgs();
            if(options.Contains("--live-workflow-test")) { await VerifyLiveAudioControls();Close();return; }
            if (options.Contains("--feature-test")) { await VerifyFeatureControls(); Close(); return; }
            if (options.Any(a => a is "--render-preview" or "--render-all" or "--render-themes" or "--theme-test"))
            {
                if (options.Contains("--render-compact")) { Width = MinWidth; Height = MinHeight; }
                await Task.Delay(500);
                Directory.CreateDirectory(Path.Combine(store.Root, "artifacts"));
                if (options.Contains("--render-filled"))
                {
                    if(!File.Exists(Path.Combine(store.Root,"theme-qa.marker")))throw new InvalidOperationException("Filled UI renders require an isolated QA workspace.");
                    string fixture=Path.Combine(store.Root,"artifacts","synthetic-reference.wav");
                    using(var writer=new WaveFileWriter(fixture,WaveFormat.CreateIeeeFloatWaveFormat(48000,1)))
                    {
                        var pcm=new float[96000];
                        for(int n=0;n<pcm.Length;n++)pcm[n]=(float)(.12*Math.Sin(n*2*Math.PI*220/48000)*Math.Pow(Math.Sin(n*Math.PI/pcm.Length),2));
                        writer.WriteSamples(pcm,0,pcm.Length);
                    }
                    var profile=new VoiceProfile{Id="ui-fixture",Name="Nova · UI fixture",References=[fixture],ReferenceTranscript="A quiet breath. A clear sentence. The last word finishes.",Provenance="Generated locally for interface validation."};
                    refreshingVoices=true;VoicePicker.ItemsSource=new[]{profile};VoicePicker.SelectedItem=profile;LibraryVoiceList.ItemsSource=new[]{profile};LibraryVoiceList.SelectedItem=profile;refreshingVoices=false;
                    lastOutput=fixture;await PreviewSignal.LoadAsync(fixture);UpdateLiveControls();
                }
                if (options.Contains("--theme-test")) await VerifyThemeControls();
                int count = options.Contains("--render-preview") || options.Contains("--render-dpi") ? 1 : Screens.Items.Count;
                bool both = options.Contains("--render-themes") || options.Contains("--theme-test");
                string[] themes = both ? ["Light", "Dark"] : [ThemeManager.IsDark ? "Dark" : "Light"];
                foreach (string theme in themes)
                {
                ApplyTheme(theme, false);
                for (int index = 0; index < count; index++)
                {
                    int page=options.Contains("--render-dpi")?3:index;
                    if (page == 3) workspaceMode = 0;
                    Screens.SelectedIndex = page; UpdateLayout(); await Task.Delay(100);
                    foreach(int dpi in options.Contains("--render-dpi")?new[]{96,120,144,192}:new[]{96})
                    {
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Round(RootLayout.ActualWidth*dpi/96d), (int)Math.Round(RootLayout.ActualHeight*dpi/96d), dpi, dpi, System.Windows.Media.PixelFormats.Pbgra32);
                    var rendered = new System.Windows.Media.DrawingVisual();
                    using (var drawing = rendered.RenderOpen()) drawing.DrawRectangle(new System.Windows.Media.VisualBrush(RootLayout) { ViewboxUnits=System.Windows.Media.BrushMappingMode.Absolute, Viewbox=new Rect(0,0,RootLayout.ActualWidth,RootLayout.ActualHeight), Stretch=System.Windows.Media.Stretch.Fill }, null, new Rect(0, 0, RootLayout.ActualWidth, RootLayout.ActualHeight));
                    bitmap.Render(rendered);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    string name = page == 0 ? "desktop-preview.png" : $"desktop-screen-{page}.png";
                    string prefix = (options.Contains("--render-dpi")?$"dpi-{dpi}-":"")+(options.Contains("--render-filled")?"filled-":"")+(options.Contains("--render-compact") ? "compact-" : "");
                    using var file = File.Create(Path.Combine(store.Root, "artifacts", prefix + (both ? theme.ToLowerInvariant()+"-"+name : name))); encoder.Save(file);
                    }
                }
                }
                Close();
            }
        };
        initializing = false;
        UpdateNavigation(); UpdateLiveControls();
    }
    private static double Db(float value) => 20 * Math.Log10(Math.Max(value, .000001));
    private bool applyingTheme;
    private void ApplyTheme(string? theme, bool save)
    {
        applyingTheme = true;
        try
        {
            ThemeManager.Apply(theme);
            ThemeToggle.Content = ThemeManager.IsDark ? "☀ Light mode" : "☾ Dark mode";
            ThemePicker.SelectedIndex = ThemeManager.IsDark ? 1 : 0;
            if (save) { store.Settings.Theme = ThemeManager.IsDark ? "Dark" : "Light"; store.Save(); }
        }
        finally { applyingTheme = false; }
    }
    private void ThemeClick(object sender, RoutedEventArgs e)
    {
        try { ApplyTheme(ThemeManager.IsDark ? "Light" : "Dark", true); }
        catch (Exception ex) { Status("Could not save theme preference: " + ex.Message); }
    }
    private void ThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingTheme || initializing || store == null) return;
        try { ApplyTheme(ThemePicker.SelectedIndex == 1 ? "Dark" : "Light", true); }
        catch (Exception ex) { Status("Could not save theme preference: " + ex.Message); }
    }
    private static double ThemeContrast(string foreground, string background)
    {
        double Luminance(string key)
        {
            var color = ((System.Windows.Media.SolidColorBrush)Application.Current.FindResource(key)).Color;
            double Channel(byte value) { double c = value / 255.0; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        }
        double a = Luminance(foreground), b = Luminance(background);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
    private void NavigateClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out int index) && index >= 0 && index < Screens.Items.Count)
            Screens.SelectedIndex = index;
        if (Screens.SelectedIndex == 7) RefreshGallery();
    }
    private void UpdateNavigation()
    {
        Button[] navigation = [Nav0, Nav1, Nav2, Nav3, Nav4, Nav5, Nav6];
        for (int index = 0; index < navigation.Length; index++)
        {
            navigation[index].SetResourceReference(Control.ForegroundProperty, "InkBrush");
            if (index == Screens.SelectedIndex) navigation[index].SetResourceReference(Control.BackgroundProperty, "NavSelectedBrush");
            else navigation[index].Background = System.Windows.Media.Brushes.Transparent;
            navigation[index].FontWeight = index == Screens.SelectedIndex ? FontWeights.SemiBold : FontWeights.Normal;
        }
        UpdateDashboard();
    }
    private void UpdateLiveControls() => UpdateSessionControls();
    private static string FindRoot()
    {
        string? configured = Environment.GetEnvironmentVariable("VOICEMOLE_ROOT");
        if (configured != null && Directory.Exists(Path.Combine(configured, "workers"))) return configured;
        for (var path = new DirectoryInfo(AppContext.BaseDirectory); path != null; path = path.Parent)
            if (Directory.Exists(Path.Combine(path.FullName, "workers"))) return path.FullName;
        throw new DirectoryNotFoundException("Launch with Start-Voicemole.cmd from the Voicemole workspace.");
    }
    private VoiceProfile Voice(bool requireReference = true)
    {
        if (VoicePicker.SelectedItem is not VoiceProfile profile) throw new InvalidOperationException("Create and select a voice in Voice Library.");
        if (requireReference && (profile.References.Count == 0 || !File.Exists(profile.References[0]))) throw new InvalidOperationException("Add a voice reference recording in Voice Library.");
        return profile;
    }
    private int statusVersion;
    private async void Status(string text)
    {
        StatusText.Text = text;
        StatusToast.Visibility = Visibility.Visible;
        int version = ++statusVersion;
        await Task.Delay(7000);
        if (version == statusVersion && !closing && currentJob==null && !cancelling) StatusToast.Visibility = Visibility.Collapsed;
    }
    private void Log(string text)
    {
        JobLog.AppendText(text + Environment.NewLine);
        if (JobLog.Text.Length > 40000) JobLog.Text = JobLog.Text[^30000..];
        JobLog.ScrollToEnd();
        try
        {
            Directory.CreateDirectory(Path.Combine(store.Data, "logs"));
            File.AppendAllText(Path.Combine(store.Data, "logs", DateTime.Now.ToString("yyyy-MM-dd") + ".log"), text + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status("Cannot write job log: " + ex.Message); }
    }
    private void RefreshVoices(string? selected = null) => RefreshVoiceCollection(selected);
    private void RefreshDevices()
    {
        refreshingDevices = true;
        try
        {
            var inputs = AudioService.Devices(DataFlow.Capture); var outputs = AudioService.Devices(DataFlow.Render);
            MicrophonePicker.ItemsSource = inputs; OutputPicker.ItemsSource = outputs; MonitorPicker.ItemsSource = outputs;
            MicrophonePicker.SelectedItem = inputs.FirstOrDefault(d => d.Id == store.Settings.MicrophoneId) ?? inputs.FirstOrDefault(d => d.IsDefault&&!d.IsVirtual) ?? inputs.FirstOrDefault(d => !d.IsVirtual);
            OutputPicker.SelectedItem = outputs.FirstOrDefault(d => d.Id == store.Settings.OutputId) ?? outputs.FirstOrDefault(d => d.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            MonitorPicker.SelectedItem = outputs.FirstOrDefault(d => d.Id == store.Settings.MonitorId) ?? outputs.FirstOrDefault(d => d.IsHeadphones&&!d.IsVirtual) ?? outputs.FirstOrDefault(d => d.IsDefault&&!d.IsVirtual);
            // Restore devices/volume, never display an active monitor before capture starts.
            MonitorEnabled.IsChecked = false;
            FastMode.IsChecked = store.Settings.FastConversion;
            MonitorVolume.Value=store.Settings.MonitorVolume; MonitorOriginal.IsChecked=store.Settings.MonitorOriginal;
            LibrarySortPicker.SelectedIndex=store.Settings.VoiceSort=="library"?1:0;
            UpdateCableRouteInfo(outputs,inputs);
        }
        catch (Exception ex) { Status("Audio device enumeration failed: " + ex.Message); }
        finally { refreshingDevices = false; }
    }
    private async void DeviceSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(initializing||refreshingDevices||store==null||audio.IsStopping||currentJob!=null||cancelling)return;
        if(ReferenceEquals(sender,MonitorPicker)&&player!=null)StopPreview();
        if(audio.IsRunning)
        {
            await ChangeSession(async()=>
            {
                if(ReferenceEquals(sender,MonitorPicker)&&MonitorEnabled.IsChecked==true)
                    audio.ConfigureMonitor(RequireHeadphones().Id,!conversionOn||MonitorOriginal.IsChecked==true,MonitorVolume.Value);
                if(ReferenceEquals(sender,OutputPicker)&&BroadcastEnabled.IsChecked==true&&OutputPicker.SelectedItem is AudioDevice target)
                    audio.ConfigureBroadcast(RequireVirtualOutput().Id);
                SaveMonitorPreferences();UpdateCableRouteInfo(AudioService.Devices(DataFlow.Render),AudioService.Devices(DataFlow.Capture));await Task.CompletedTask;
            });
        }
        else { try { SaveMonitorPreferences();UpdateCableRouteInfo(AudioService.Devices(DataFlow.Render),AudioService.Devices(DataFlow.Capture));UpdateLiveControls(); }catch(Exception ex) { Status(ex.Message); } }
    }
    private void RefreshSetup()
    {
        bool Has(string file) => File.Exists(store.Resolve(file));
        bool adapter = false;
        if (Has(".runtime/adapter-validation.json"))
        {
            try { using var validation = JsonDocument.Parse(File.ReadAllText(store.Resolve(".runtime/adapter-validation.json"))); adapter = validation.RootElement.TryGetProperty("passed", out var passed) && passed.ValueKind == JsonValueKind.True; }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        bool cable = false;
        try { UpdateCableRouteInfo(AudioService.Devices(DataFlow.Render),AudioService.Devices(DataFlow.Capture));cable=store.Settings.VirtualMicInputId!=null; }
        catch (Exception ex) { CableRouteText.Text="Could not enumerate virtual microphone endpoints: "+ex.Message; }
        SetupReport.Text = string.Join("\n", new[] { "Windows desktop + audio engine: ready",
            "Media/research tools: " + (Has(store.Settings.PythonTools) ? "installed" : "setup required"),
            "Conversion runtime: " + (Has(store.Settings.PythonSeed) ? "installed; weights checked on use" : "setup required"),
            "TTS runtime: " + (Has(store.Settings.PythonTts) ? "installed; weights checked on use" : "setup required"),
            "Research server: " + (Has(store.Settings.LlamaServer) ? "installed" : "setup required"),
            "Research model: " + (Has(store.Settings.ResearchModel) ? "downloaded" : "download via Setup research"),
            "1.7B adapter training: " + (adapter ? "GPU validation passed" : "disabled until GPU validation passes"),
            "Virtual microphone: " + (cable ? "render and matching recording endpoints detected" : "install VB-CABLE separately; monitoring and studio exports remain available") });
    }
    private void UpdateCableRouteInfo(IReadOnlyList<AudioDevice> render,IReadOnlyList<AudioDevice> capture)
    {
        var selected=OutputPicker?.SelectedItem as AudioDevice;
        var cable=selected!=null&&selected.Name.Contains("CABLE",StringComparison.OrdinalIgnoreCase)?selected:
            render.FirstOrDefault(d=>d.Name.Contains("CABLE Input",StringComparison.OrdinalIgnoreCase));
        var counterpart=cable==null?null:VirtualCableRoutes.RecordingFor(cable,capture);
        store.Settings.VirtualMicInputId=counterpart?.Id;
        CableRouteText.Text=cable==null?"Virtual cable not detected. Install VB-CABLE manually; this app will not install audio drivers.":counterpart==null?
            $"Playback endpoint detected: {cable.Name}. Its matching recording endpoint was not found; check that the cable driver is enabled.":
            $"Detected route: VoiceMole → {cable.Name} → {counterpart.Name}. In Discord open User Settings → Voice & Video → Input Device and select “{counterpart.Name}”.";
    }
    private async Task<WorkerClient> Worker(string engine, CancellationToken ct)
    {
        if (workers.TryGetValue(engine, out var existing) && existing.Connected) return existing;
        if (existing != null) await existing.DisposeAsync();
        string python = engine switch { "seed" or "analysis" => store.Settings.PythonSeed, "tts" => store.Settings.PythonTts, _ => store.Settings.PythonTools };
        if (!File.Exists(store.Resolve(python))) throw new FileNotFoundException($"Run Setup {engine} in Settings first.");
        var worker = new WorkerClient();
        worker.Log += text => Dispatcher.BeginInvoke(() => Log(text));
        worker.Event += (name, data) => Dispatcher.BeginInvoke(async () =>
        {
            if (name == "progress")
            {
                if(engine=="analysis"&&audio.IsRunning)return;
                var text = data.GetProperty("text").GetString() ?? ""; Log(text); Status(text.Length > 180 ? text[..180] : text);
                var training=(VoicePicker.SelectedItem as VoiceProfile)?.TrainingRuns.LastOrDefault(r=>r.Status=="running"&&r.Engine==engine);
                if(training!=null) { training.Progress=text;store.Save(); }
                if (data.TryGetProperty("fraction", out var fraction) && fraction.ValueKind == JsonValueKind.Number)
                { JobProgress.IsIndeterminate = false; JobProgress.Value = fraction.GetDouble() * 100; }
            }
            else if (name == "live_metrics")
            {
                if(!ReferenceEquals(worker,workers.GetValueOrDefault("seed"))||data.TryGetProperty("session_id",out var liveSession)&&liveSession.GetString()!=audio.SessionId)return;
                inferenceMs = data.GetProperty("inference_ms").GetDouble(); queueMs = data.GetProperty("input_queue_ms").GetDouble(); algorithmMs = data.GetProperty("algorithm_ms").GetDouble();
                if (!data.GetProperty("sustainable").GetBoolean()) Status("Conversion is slower than the incoming audio. Free GPU resources or select faster mode.");
            }
            else if (name is "live_error" or "disconnected")
            {
                if(engine=="seed"&&ReferenceEquals(worker,workers.GetValueOrDefault("seed"))&&audio.IsRunning)
                {
                    if(data.TryGetProperty("session_id",out var failedSession)&&failedSession.GetString()!=audio.SessionId)return;
                    await HandleAudioFailure(data.TryGetProperty("error",out var error)?error.GetString()??"Worker stopped":"Worker stopped");
                }
                else Log(data.ToString());
            }
        });
        try { await worker.StartAsync(store.Resolve(python), store.Root, engine, ct); workers[engine] = worker; return worker; }
        catch { await worker.DisposeAsync(); throw; }
    }
    private async Task ReleaseGpu(string keep)
    {
        StopResearchModel();
        foreach (string engine in workers.Keys.Where(e => e is "seed" or "tts" && e != keep).ToArray())
        { await workers[engine].DisposeAsync(); workers.Remove(engine); }
    }
    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (currentJob != null || cancelling) { Status("A job is running or cancelling. Wait for it to finish first."); return; }
        if (audio.IsRunning || audio.IsStopping) { Status("Stop live audio and wait for cleanup before starting another job."); return; }
        currentJob = new(); JobProgress.Visibility = Visibility.Visible; JobProgress.IsIndeterminate = true;
        Status("Starting local processing…");
        UpdateLiveControls();
        VoicePicker.IsEnabled = BypassEnabled.IsEnabled = false;
        try { await action(currentJob.Token); }
        catch (OperationCanceledException) { Status("Job cancelled. Originals and checkpoints remain available."); }
        catch (Exception ex) { Log(ex.ToString()); Status(ex.Message); }
        finally { currentJob.Dispose(); currentJob = null; JobProgress.Visibility = Visibility.Collapsed; VoicePicker.IsEnabled = BypassEnabled.IsEnabled = !audio.IsRunning; RefreshSetup(); UpdateLiveControls(); UpdateTrainingSummary(); }
    }
    private async Task<JsonElement> Call(string engine, string method, object args, CancellationToken ct)
    {
        if (auditCall != null) return await auditCall(engine, method, args, ct);
        if (engine is "seed" or "tts") await ReleaseGpu(engine);
        return await (await Worker(engine, ct)).CallAsync(method, args, ct);
    }
    private void Result(JsonElement result, TextBox? report = null)
    {
        if (result.TryGetProperty("output", out var output)) lastOutput = output.GetString();
        if (report != null) report.Text = JsonSerializer.Serialize(result, JsonData.Options);
        Log(JsonSerializer.Serialize(result, JsonData.Options)); Status("Complete. Preview the result or export it.");
    }
    private void VoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (store == null || VoicePicker.SelectedItem is not VoiceProfile voice) return;
        if(audio.IsRunning&&!selectingVoice&&voice.Id!=activeVoiceId)
        {
            selectingVoice=true;VoicePicker.SelectedItem=store.Voices.FirstOrDefault(v=>v.Id==activeVoiceId);selectingVoice=false;
            _=UseVoice(voice,false);return;
        }
        initializing = true;
        VoiceName.Text = voice.Name; ReferenceTranscript.Text = voice.ReferenceTranscript; ProvenanceText.Text = voice.Provenance;
        ReferenceList.ItemsSource = ReferenceEntries(voice); DatasetId.Text = voice.DatasetId ?? "";
        if(voice.DatasetId!=null&&File.Exists(DatasetPath()))
        {
            try { using var dataset=JsonDocument.Parse(File.ReadAllText(DatasetPath()));foreach(var source in dataset.RootElement.GetProperty("sources").EnumerateArray())
                foreach(var entry in voice.ReferenceMetadata.Where(r=>r.Sha256==source.GetProperty("id").GetString()))entry.DatasetSourceId=source.GetProperty("id").GetString(); }
            catch(Exception ex) when(ex is IOException or JsonException or KeyNotFoundException) { Log("Source links unavailable: "+ex.Message); }
        }
        store.Settings.SelectedVoiceId=voice.Id;
        if(voice.ReferenceTranscript.Length==0) { voice.ReferenceTranscript=voice.ReferenceMetadata.FirstOrDefault(m=>m.Path==voice.References.FirstOrDefault())?.Transcript??"";ReferenceTranscript.Text=voice.ReferenceTranscript; }
        ReferenceList.SelectedIndex=voice.References.Count>0?0:-1;
        ReferenceAnalysisReport.Text="Analyze the current references; importing clips alone does not train the model.";
        if(voice.ReferenceAnalysis!=null&&File.Exists(voice.ReferenceAnalysis))
        { try { using var report=JsonDocument.Parse(File.ReadAllText(voice.ReferenceAnalysis));ReferenceAnalysisReport.Text=FormatReferenceAnalysis(report.RootElement); }catch(Exception ex) when(ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { ReferenceAnalysisReport.Text="Reference report needs to be regenerated: "+ex.Message; } }
        if(store.Voices.Any(item=>item.Id==voice.Id))try { store.Save(); }catch(Exception ex) { Status("Could not save reference metadata: "+ex.Message); }
        RestoreVersionHistory(voice);
        UpdateTrainingSummary();
        InputGain.Value = voice.Audio.InputGainDb; OutputGain.Value = voice.Audio.OutputGainDb;
        NoiseReduction.Value = voice.Audio.NoiseReduction; DetailBlend.Value = voice.Audio.SourceDetailBlend;
        DiffusionSteps.Value = voice.Audio.LiveDiffusionSteps; LiveBlockSize.Value = voice.Audio.LiveBlockMs; CalibrateBuffer.IsChecked = voice.Audio.CalibrateLiveBuffer;
        ExpanderEnabled.IsChecked = voice.Audio.ExpanderEnabled; CompressorEnabled.IsChecked = voice.Audio.CompressorEnabled;
        ExpanderThreshold.Text = voice.Audio.ExpanderThresholdDb.ToString(CultureInfo.InvariantCulture);
        ExpanderHold.Text = voice.Audio.ExpanderHoldMs.ToString(CultureInfo.InvariantCulture);
        ExpanderRelease.Text = voice.Audio.ExpanderReleaseMs.ToString(CultureInfo.InvariantCulture);
        VoiceHint.Text = voice.References.Count == 0 ? "Add a reference to begin." : $"{voice.References.Count} reference(s) · local";
        VoiceHint.Opacity = 1;
        VoiceHint.Background = null;
        CheckpointText.Text = $"Realism conversion: {voice.ConversionCheckpoint ?? "Seed-VC reference model"}\nFaster conversion: {voice.FastConversionCheckpoint ?? "Seed-VC streaming model"}\nTTS: {voice.TtsAdapter ?? voice.TtsCheckpoint ?? "Qwen reference model"}\nReviewed breath clips: {voice.BreathClips.Count}";
        initializing = false;
        if(!refreshingVoices) { refreshingVoices=true;LibraryVoiceList.SelectedItem=voice;refreshingVoices=false; }
    }
    private void AudioSettingChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveAudio();
    private void AudioSettingClicked(object sender, RoutedEventArgs e) => SaveAudio();
    private void SaveAudio()
    {
        if (initializing || store == null || VoicePicker.SelectedItem is not VoiceProfile voice) return;
        try
        {
        double Number(TextBox box, double fallback, double minimum, double maximum) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
        voice.Audio.InputGainDb = InputGain.Value; voice.Audio.OutputGainDb = OutputGain.Value;
        voice.Audio.NoiseReduction = NoiseReduction.Value; voice.Audio.SourceDetailBlend = DetailBlend.Value;
        voice.Audio.LiveDiffusionSteps = (int)DiffusionSteps.Value; voice.Audio.LiveBlockMs = (int)LiveBlockSize.Value; voice.Audio.CalibrateLiveBuffer = CalibrateBuffer.IsChecked == true;
        voice.Audio.ExpanderEnabled = ExpanderEnabled.IsChecked == true; voice.Audio.CompressorEnabled = CompressorEnabled.IsChecked == true;
        voice.Audio.ExpanderThresholdDb = Number(ExpanderThreshold, -55, -90, -10);
        voice.Audio.ExpanderHoldMs = Number(ExpanderHold, 350, 0, 5000); voice.Audio.ExpanderReleaseMs = Number(ExpanderRelease, 500, 50, 5000);
        ExpanderThreshold.Text = voice.Audio.ExpanderThresholdDb.ToString(CultureInfo.InvariantCulture);
        ExpanderHold.Text = voice.Audio.ExpanderHoldMs.ToString(CultureInfo.InvariantCulture);
        ExpanderRelease.Text = voice.Audio.ExpanderReleaseMs.ToString(CultureInfo.InvariantCulture);
        audio.Processor.Settings = voice.Audio; store.Save();
        }
        catch (Exception ex) { Status("Could not save audio settings: " + ex.Message); }
    }
    private void RoutingSettingClick(object sender, RoutedEventArgs e)
    {
        if (initializing || store == null || audio.IsRunning || currentJob != null || cancelling) return;
        try { store.Settings.Monitoring=MonitorEnabled.IsChecked==true;store.Settings.FastConversion=FastMode.IsChecked==true;store.Save(); }
        catch(Exception ex) { Status(ex.Message); }
    }
    private async void StartLiveClick(object sender,RoutedEventArgs e) => await ChangeSession(ToggleConversion);
    private async Task StopLive() => await StopSessionCore();
    private async void StopLiveClick(object sender,RoutedEventArgs e)
    { if(currentJob!=null) { CancelClick(sender,e);return; }await ChangeSession(async()=> { await StopSessionCore();MonitorEnabled.IsChecked=false;BroadcastEnabled.IsChecked=false;privatePreview=false;Status(audio.LastError==null?"Stopped. Captured audio and pending tails finalized.":"Stopped after an audio error. Saved recordings may be incomplete: "+audio.LastError); }); }
    private void MuteClick(object? sender,RoutedEventArgs e) { audio.Muted=!audio.Muted;MuteButton.Content=audio.Muted?"Unmute":"Mute"; }
    private void BypassChanged(object sender,RoutedEventArgs e) { if(!audio.IsRunning)audio.Bypass=BypassEnabled.IsChecked==true; }
    private async void RecordClick(object sender,RoutedEventArgs e) => await ChangeRecording(false);
    private string[] ChooseFiles(bool multiple = false, string filter = "Audio and video|*.wav;*.flac;*.mp3;*.m4a;*.ogg;*.opus;*.mp4;*.mkv;*.webm|All files|*.*")
    { if (auditChoose != null) return auditChoose(multiple, filter); var dialog = new OpenFileDialog { Multiselect = multiple, Filter = filter }; return dialog.ShowDialog(this) == true ? dialog.FileNames : []; }
    private void ChooseStudioClick(object sender, RoutedEventArgs e) { var paths = ChooseFiles(); if (paths.Length > 0) StudioSource.Text = paths[0]; }
    private async Task<string> Decode(string source, CancellationToken ct)
    {
        var result = await Call("tools", "decode", new { source }, ct); return result.GetProperty("output").GetString()!;
    }
    private async void ConvertClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    { var voice = Voice(); string source = await Decode(StudioSource.Text, ct); Result(await Call("seed", "convert", new { source, profile = voice }, ct), StudioReport); });
    private async void AnalyzeClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    { string source = await Decode(StudioSource.Text, ct); Result(await Call("tools", "analyze", new { source }, ct), StudioReport); });
    private async void CleanupClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    { string source = await Decode(StudioSource.Text, ct); Result(await Call("tools", "cleanup", new { source, strength = NoiseReduction.Value }, ct), StudioReport); });
    private async void SeparateClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    { string source = await Decode(StudioSource.Text, ct); Result(await Call("seed", "separate", new { source }, ct), StudioReport); });
    private void InspectWaveformClick(object sender, RoutedEventArgs e)
    { try { string source = lastOutput ?? StudioSource.Text; var window = new WaveformWindow(source) { Owner = this }; if (auditWaveform != null) auditWaveform(window); else window.Show(); } catch (Exception ex) { Status(ex.Message); } }
    private async void CompareClick(object sender, RoutedEventArgs e)
    {
        string[] sources = ChooseFiles(true); if (sources.Length < 2) return;
        await Run(async ct => { var result = await Call("tools", "compare", new { sources }, ct); lastComparison = result.GetProperty("report").GetString(); Result(result, StudioReport); Status("Matched samples saved. Open the comparison folder to score each voice."); });
    }
    private void OpenComparisonClick(object sender, RoutedEventArgs e) { if (lastComparison != null) Open(Path.GetDirectoryName(lastComparison)!); }
    private async void MeasureLatencyClick(object sender, RoutedEventArgs e)
    {
        string[] source = ChooseFiles(); if (source.Length == 0) return; string[] captured = ChooseFiles(); if (captured.Length == 0) return;
        await Run(async ct => Result(await Call("tools", "latency", new { source = source[0], captured = captured[0] }, ct), StudioReport));
    }
    private async void TtsClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        var voice=Voice(false);
        if(voice.TtsCheckpoint==null&&voice.TtsAdapter==null)
        {
            if(voice.References.Count==0||!File.Exists(voice.References[0]))throw new InvalidOperationException("Choose a voice with an available audio reference, or activate a compatible TTS checkpoint in Voice Library.");
            await EnsureReferenceTranscript(voice,ct);
        }
        if(string.IsNullOrWhiteSpace(TtsText.Text))throw new InvalidOperationException("Enter text before generating speech.");
        var result=await Call("tts","tts",new { profile=voice,text=TtsText.Text },ct);Result(result);TtsReport.Text=$"Generated {result.GetProperty("duration_seconds").GetDouble():F1} seconds · model native rate {result.GetProperty("native_model_rate").GetInt32():N0} Hz · saved locally. Use Play / Pause or Export WAV below.";
    });
    private void CreateVoiceClick(object sender, RoutedEventArgs e)
    {
        if (audio.IsRunning || audio.IsStopping || currentJob != null || cancelling) { Status("Finish the current job and stop audio before changing voices."); return; }
        try
        {
        var voice = new VoiceProfile { Name = string.IsNullOrWhiteSpace(VoiceName.Text) ? "My voice" : VoiceName.Text.Trim() };
        store.Voices.Add(voice); store.Save(); RefreshVoices(voice.Id); Screens.SelectedIndex = 3;
        }
        catch (Exception ex) { Status("Could not create voice: " + ex.Message); }
    }
    private void SaveVoiceClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || audio.IsRunning) { Status("Stop audio and finish the current job before editing voice references."); return; }
        try { var voice = Voice(false); if (string.IsNullOrWhiteSpace(VoiceName.Text)) throw new InvalidOperationException("Enter a voice name."); voice.Name = VoiceName.Text.Trim();
            var selected=ReferenceList.SelectedItem as VoiceReferenceMetadata;
            if(selected!=null) { selected.Transcript=ReferenceTranscript.Text;selected.Provenance=ProvenanceText.Text; }
            if(selected==null||selected.Path==voice.References.FirstOrDefault()) { voice.ReferenceTranscript=ReferenceTranscript.Text;voice.Provenance=ProvenanceText.Text; }
            store.Save(); RefreshVoices(voice.Id);if(selected!=null)ReferenceList.SelectedItem=voice.ReferenceMetadata.FirstOrDefault(item=>item.Id==selected.Id); }
        catch (Exception ex) { Status(ex.Message); }
    }
    private void FavoriteClick(object sender, RoutedEventArgs e)
    { if(currentJob!=null||cancelling)return;try { ToggleFavorite(Voice(false)); }catch(Exception ex) { Status(ex.Message); } }
    private async void AddReferenceClick(object sender, RoutedEventArgs e)
    {
        var sources = ChooseFiles(true); if (sources.Length == 0) return;
        if(!ConfirmReferenceImport(false))return;
        await Run(async ct => { foreach(string source in sources) await ImportReference(source, ct); });
    }
    private async void AddBreathClick(object sender, RoutedEventArgs e)
    {
        var files = ChooseFiles(); if (files.Length == 0) return;
        await Run(async ct => { var voice = Voice(false); string source = await Decode(files[0], ct); voice.BreathClips.Add(source); store.Save(); RefreshVoices(voice.Id); Status($"Breath clip added. Insert {{{{breath:{voice.BreathClips.Count - 1}}}}} in TTS text."); });
    }
    private void RemoveReferenceClick(object sender, RoutedEventArgs e)
    { if (currentJob != null || cancelling || audio.IsRunning || audio.IsStopping) { Status("Finish the current job before editing references."); return; } try { if (ReferenceList.SelectedItem is VoiceReferenceMetadata selected) { var voice = Voice(false); if (voice.References.FirstOrDefault() == selected.Path) voice.ReferenceTranscript = ""; voice.References.Remove(selected.Path); voice.ReferenceMetadata.RemoveAll(item=>item.Id==selected.Id||item.Path==selected.Path);voice.ReferenceAnalysis=null;
        string owned=Path.GetFullPath(Path.Combine(store.Data,"references",voice.Id))+Path.DirectorySeparatorChar;
        if(Path.GetFullPath(selected.Path).StartsWith(owned,StringComparison.OrdinalIgnoreCase)) { File.Delete(selected.Path+".json");File.Delete(selected.Path); }
        store.Save(); RefreshVoices(voice.Id); } } catch (Exception ex) { Status("Could not remove reference: " + ex.Message); } }
    private void PreviewReferenceClick(object sender, RoutedEventArgs e) { if (ReferenceList.SelectedItem is VoiceReferenceMetadata entry) Play(entry.Path); }
    private void SelectConversionCheckpointClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || audio.IsRunning || cancelling) { Status("Finish the current job and stop audio before changing models."); return; }
        var checkpoints = ChooseFiles(false, "Trusted local Seed checkpoints|*.pth"); if (checkpoints.Length == 0) return;
        var configs = ChooseFiles(false, "Seed configuration|*.yml;*.yaml"); if (configs.Length == 0) return;
        try { var voice = Voice(false); voice.ConversionCheckpoint = checkpoints[0]; voice.ConversionConfig = configs[0]; store.Save(); RefreshVoices(voice.Id); }
        catch (Exception ex) { Status(ex.Message); }
    }
    private void SelectTtsCheckpointClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || audio.IsRunning || cancelling) { Status("Finish the current job and stop audio before changing models."); return; }
        var files = ChooseFiles(false, "TTS checkpoint configuration|config.json;adapter.json"); if (files.Length == 0) return;
        try { var voice = Voice(false); string folder = Path.GetDirectoryName(files[0])!; voice.TtsAdapter = Path.GetFileName(files[0]) == "adapter.json" ? folder : null; voice.TtsCheckpoint = voice.TtsAdapter == null ? folder : null; store.Save(); RefreshVoices(voice.Id); }
        catch (Exception ex) { Status(ex.Message); }
    }
    private async Task Import(string[] sources, CancellationToken ct)
    {
        if(sources.Length==0)throw new InvalidOperationException("Choose files or enter media links first.");
        if(string.IsNullOrWhiteSpace(DatasetId.Text))DatasetId.Text=Guid.NewGuid().ToString("N");
        if(VoicePicker.SelectedItem is VoiceProfile existing) { existing.DatasetId=DatasetId.Text;store.Save(); }
        UpdateTrainingSummary();
        var result = await Call("tools", "import", new { sources, dataset_id = DatasetId.Text.Trim(), permission = DatasetPermission.Text }, ct);
        DatasetId.Text = result.GetProperty("dataset_id").GetString() ?? "";
        string failures=ImportFailures(result);
        if(result.TryGetProperty("source_count",out var count)&&count.GetInt32()==0)
        { Result(result,TrainingReport);UpdateTrainingSummary();Status("No files imported. See the import errors in Training.");TrainingReport.Text=failures;return; }
        if(VoicePicker.SelectedItem==null)
        {
            var imported=new VoiceProfile { Name=result.TryGetProperty("voice_name_hint",out var name)?name.GetString()??"Imported voice":"Imported voice",DatasetId=DatasetId.Text };
            store.Voices.Add(imported);store.Save();RefreshVoices(imported.Id);
        }
        if (VoicePicker.SelectedItem is VoiceProfile voice) { voice.DatasetId = DatasetId.Text; store.Save(); }
        Result(result, TrainingReport); Status("Sources saved. AI is preparing transcripts and clips…");
        try
        {
            var prepared=await Call("tools","prepare",new { dataset_id=DatasetId.Text.Trim(),include_unreviewed=true },ct);
            Result(prepared,TrainingReport);
            if(VoicePicker.SelectedItem is VoiceProfile target&&target.References.Count==0&&prepared.TryGetProperty("reference",out var reference))
            {
                target.References.Add(reference.GetString()!);target.ReferenceTranscript=prepared.GetProperty("reference_transcript").GetString()??"";
                target.Provenance=DatasetPermission.Text;store.Save();RefreshVoices(target.Id);
            }
            if(prepared.TryGetProperty("preparation_report",out var report)&&report.TryGetProperty("notes",out var notes))
                TrainingReport.Text="AI preparation complete\n"+string.Join("\n",notes.EnumerateArray().Select(note=>note.GetString()))+"\nSuggested optimizer budget: "+report.GetProperty("suggested_steps").GetInt32()+" steps. Review before training.";
            if(AutoSpeakerCheck.IsChecked==true&&File.Exists(store.Resolve(store.Settings.PythonSeed)))
            {
                try
                {
                    var check=await Call("seed","analyze_dataset",new { dataset_id=DatasetId.Text.Trim(),include_unreviewed=true,reference=(VoicePicker.SelectedItem as VoiceProfile)?.References.FirstOrDefault() },ct);
                    Log(check.ToString()); TrainingReport.AppendText("\nSpeaker consistency checks saved. Listen to flagged regions in dataset review.");
                }
                catch(Exception ex) when(ex is not OperationCanceledException) { TrainingReport.AppendText("\nSpeaker checks incomplete: "+ex.Message); }
            }
            if(failures.Length>0)TrainingReport.AppendText("\n\nFiles that could not be imported:\n"+failures);
            UpdateTrainingSummary();
            Status(failures.Length>0?"Some imports failed; successful recordings are prepared. See Training for details.":"AI preparation complete. Review sources and clips before training; transcripts can be corrected there.");
        }
        catch(Exception ex) when(ex is not OperationCanceledException) { TrainingReport.AppendText("\nPreparation failed: "+ex.Message+"\n"+failures);UpdateTrainingSummary();Status("Sources are saved. Automatic preparation failed: "+ex.Message+" Retry Prepare transcripts + clips."); }
    }
    private bool ConfirmDatasetImport()
    {
        var dialog=SourceDialog(false,DatasetPermission.Text);if(dialog==null)return false;
        DatasetPermission.Text=dialog.SourceDetails;return true;
    }
    private async void ImportClipsClick(object sender, RoutedEventArgs e) { var sources = ChooseFiles(true); if (sources.Length > 0 && ConfirmDatasetImport()) await Run(ct => Import(sources, ct)); }
    private async void ImportYouTubeClick(object sender, RoutedEventArgs e)
    {
        if(Lines(YouTubeLinks.Text).Length==0) { var dialog=SourceDialog(true,DatasetPermission.Text);if(dialog==null)return;YouTubeLinks.Text=string.Join(Environment.NewLine,dialog.Links);DatasetPermission.Text=dialog.SourceDetails; }
        else if(!ConfirmDatasetImport())return;
        await Run(ct => Import(Lines(YouTubeLinks.Text), ct));
    }
    private void ReviewDatasetClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || audio.IsRunning) { Status("Finish the current job before changing dataset review."); return; }
        try
        {
            string path = DatasetPath();var owner=VoicePicker.SelectedItem as VoiceProfile;
            if(owner?.DatasetId==DatasetId.Text.Trim())ApplyReferenceReviewToDataset(owner);
            var dialog = new DatasetReviewWindow(path) { Owner = this };
            if (auditReview != null) auditReview(dialog); else dialog.ShowDialog();
            if(dialog.Saved&&owner!=null)
            {
                using var reviewed=JsonDocument.Parse(File.ReadAllText(path));
                if(reviewed.RootElement.GetProperty("reviewed").GetBoolean())
                    foreach(var source in reviewed.RootElement.GetProperty("sources").EnumerateArray())
                    {
                        if(!source.GetProperty("approved").GetBoolean()||!source.TryGetProperty("reference_id",out var identity))continue;
                        var entry=owner.ReferenceMetadata.FirstOrDefault(r=>r.Id==identity.GetString());
                        if(entry==null||!entry.Included||!source.TryGetProperty("reviewed_analysis_revision",out var revision)||revision.GetString()!=entry.LatestAnalysis)continue;
                        entry.AnalysisReviewRequired=false;entry.ReviewStatus="Reviewed";
                    }
                store.Save();ReferenceList.Items.Refresh();
            }
            UpdateTrainingSummary();
            Status(dialog.Saved ? "Review saved. Automatic preparation is available; training requires approved sources, clips, and an approved dataset." : "Review closed. No new review was saved.");
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    private string DatasetPath()
    {
        string id = DatasetId.Text.Trim(); if (id.Length == 0 || id.Any(c => !Uri.IsHexDigit(c) && c != '-')) throw new InvalidOperationException("Import clips or enter a valid dataset ID first.");
        return Path.Combine(store.Data, "datasets", id, "manifest.json");
    }
    private async void PrepareClick(object sender, RoutedEventArgs e) => await Run(async ct => Result(await Call("tools", "prepare", new { dataset_id = DatasetId.Text.Trim(), include_unreviewed=true }, ct), TrainingReport));
    private async void SpeakerCheckClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    { Result(await Call("seed", "analyze_dataset", new { dataset_id = DatasetId.Text.Trim(), include_unreviewed=true, reference = (VoicePicker.SelectedItem as VoiceProfile)?.References.FirstOrDefault() }, ct), TrainingReport); Status("Speaker checks saved. Listen to any flagged regions in dataset review."); });
    private int Steps() => int.TryParse(TrainingSteps.Text, out int value) && value is >= 1 and <= 100000 ? value : throw new InvalidOperationException("Enter a step count between 1 and 100,000.");
    private void TrainingModeClick(object sender, RoutedEventArgs e) => UpdateLiveControls();
    private async void TrainSeedClick(object sender, RoutedEventArgs e) => await TrainImproved(false);
    private async void TrainTtsClick(object sender, RoutedEventArgs e) => await TrainImproved(true);
    private void ReviewTrainingClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || audio.IsRunning || cancelling) { Status("Finish the current job and stop audio before activating a model."); return; }
        try
        {
            if (lastTraining == null) throw new InvalidOperationException("Train a model first, or activate an existing checkpoint in Voice Library.");
            var voice = Voice(false); var result = lastTraining.Value;
            var candidate = JsonSerializer.Deserialize<VoiceProfile>(JsonSerializer.Serialize(voice, JsonData.Options), JsonData.Options)!;
            candidate.Id = Guid.NewGuid().ToString("N"); candidate.Name += " · trained preview";
            candidate.Versions=[];candidate.TrainingRuns=[];candidate.ActiveVersionId=null;
            candidate.ConditioningManifest=candidate.PreviousConditioningManifest=candidate.ReferenceAnalysis=null;candidate.ReferenceMetadata=[];
            if (result.TryGetProperty("reference", out var reference)) candidate.References = [reference.GetString()!];
            if (result.TryGetProperty("reference_transcript", out var transcript)) candidate.ReferenceTranscript = transcript.GetString()!;
            if (result.GetProperty("engine").GetString() == "seed")
            {
                if (result.GetProperty("fast").GetBoolean()) { candidate.FastConversionCheckpoint = result.GetProperty("checkpoint").GetString(); candidate.FastConversionConfig = result.GetProperty("config").GetString(); }
                else { candidate.ConversionCheckpoint = result.GetProperty("checkpoint").GetString(); candidate.ConversionConfig = result.GetProperty("config").GetString(); }
            }
            else { candidate.TtsCheckpoint = result.GetProperty("checkpoint").GetString(); candidate.TtsAdapter = result.GetProperty("adapter").GetString(); }
            store.Voices.Add(candidate); store.Save(); RefreshVoices(candidate.Id); Status("Created a separate preview voice. Your previous voice is retained; compare and select your preferred version.");
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private async void ResearchClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        foreach (string engine in workers.Keys.Where(k => k is "seed" or "tts").ToArray()) { await workers[engine].DisposeAsync(); workers.Remove(engine); }
        var result = await Call("tools", "research", new { description = ResearchDescription.Text, links = Lines(ResearchLinks.Text), local_references = (VoicePicker.SelectedItem as VoiceProfile)?.References ?? [], limit = store.Settings.SearchLimit }, ct);
        lastResearch = result.GetProperty("report").GetString();
        lastResearchData = result.TryGetProperty("data", out var data) ? data.GetString() : null;
        ResearchReport.Text = File.ReadAllText(lastResearch!); Result(result);
    });
    private void ResearchSourcesClick(object sender, RoutedEventArgs e)
    {
        if (currentJob != null || cancelling || audio.IsRunning || audio.IsStopping) { Status("Finish the current job before reviewing research sources."); return; }
        try
        {
            if (lastResearchData == null) throw new InvalidOperationException("Run research before reviewing candidate sources.");
            using var report = JsonDocument.Parse(File.ReadAllText(lastResearchData));
            var candidates = report.RootElement.GetProperty("sources").EnumerateArray()
                .Where(source => source.TryGetProperty("href", out var href) && href.ValueKind == JsonValueKind.String)
                .Select(source => source.GetProperty("href").GetString()!)
                .Where(link => Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && new[] { "youtube.com", "www.youtube.com", "youtu.be", "m.youtube.com" }.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
            if (candidates.Length == 0) { Status("This report has no YouTube candidates. Review its citations and import permitted local recordings in Training."); return; }
            YouTubeLinks.Text = string.Join(Environment.NewLine, candidates);
            DatasetPermission.Text = ""; Screens.SelectedIndex = 4;
            Status($"{candidates.Length} candidate link(s) copied. Import opens a source confirmation dialog and prepares transcripts automatically.");
        }
        catch (Exception ex) { Status("Could not review research sources: " + ex.Message); }
    }
    private void OpenResearchClick(object sender, RoutedEventArgs e) { if (lastResearch != null) Open(lastResearch); }
    private void RefreshClick(object sender, RoutedEventArgs e) { if (!audio.IsRunning && !audio.IsStopping && currentJob == null && !cancelling) RefreshDevices(); RefreshSetup(); }
    private async void SetupClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        string component = ((Button)sender).Tag.ToString()!;
        await External("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(store.Root, "scripts/setup.ps1"), "-Component", component, .. component == "Research" ? new[] { "-DownloadModels" } : Array.Empty<string>()], ct);
        Status(component + " setup complete.");
    });
    private async Task External(string executable, string[] args, CancellationToken ct)
    {
        if (auditExternal != null) { await auditExternal(executable, args, ct); return; }
        var info = new ProcessStartInfo(executable) { WorkingDirectory = store.Root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("Could not start setup.");
        process.OutputDataReceived += (_, e) => { if (e.Data != null) Dispatcher.BeginInvoke(() => Log(e.Data)); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) Dispatcher.BeginInvoke(() => Log(e.Data)); };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var cancel = ct.Register(() => { if (!process.HasExited) process.Kill(true); });
        await process.WaitForExitAsync(ct); if (process.ExitCode != 0) throw new InvalidOperationException($"Setup exited with code {process.ExitCode}; see the job log.");
    }
    private async void DownloadClick(object sender, RoutedEventArgs e) => await Run(async ct => Result(await Call(((Button)sender).Tag.ToString()!, "download", new { }, ct)));
    private async void StartResearchModelClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        await ReleaseGpu("research");
        if (!File.Exists(store.Resolve(store.Settings.ResearchModel))) throw new FileNotFoundException("Use Setup research to download the local model.");
        researchStarting = true;
        try
        {
        var info = new ProcessStartInfo(store.Resolve(store.Settings.LlamaServer)) { WorkingDirectory = store.Root, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-m", store.Resolve(store.Settings.ResearchModel), "-ngl", "99", "-c", "8192", "--host", "127.0.0.1", "--port", "8766", "--jinja" }) info.ArgumentList.Add(arg);
        researchProcess = Process.Start(info) ?? throw new IOException("Could not start local research model.");
        researchProcess.OutputDataReceived += (_, args) => { if (args.Data != null) Dispatcher.BeginInvoke(() => Log(args.Data)); };
        researchProcess.ErrorDataReceived += (_, args) => { if (args.Data != null) Dispatcher.BeginInvoke(() => Log(args.Data)); };
        researchProcess.BeginOutputReadLine(); researchProcess.BeginErrorReadLine();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (int attempt = 0; attempt < 60; attempt++)
        {
            ct.ThrowIfCancellationRequested(); if (researchProcess.HasExited) throw new IOException("Local research server exited; see log.");
            try { using var response = await client.GetAsync("http://127.0.0.1:8766/health", ct); if (response.IsSuccessStatusCode) { Status("Local research model ready."); return; } } catch (HttpRequestException) { } catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            Status("Loading local research model…"); await Task.Delay(1500, ct);
        }
        StopResearchModel(); throw new TimeoutException("Research server did not become ready.");
        }
        catch { StopResearchModel(); throw; }
        finally { researchStarting = false; }
    });
    private void StopResearchModel() { if (researchProcess != null) { if (!researchProcess.HasExited) researchProcess.Kill(true); researchProcess.Dispose(); researchProcess = null; } }
    private void StopResearchModelClick(object sender, RoutedEventArgs e)
    { try { if (researchStarting && currentJob != null) { CancelClick(sender, e); return; } StopResearchModel(); Status("Research model stopped."); } catch (Exception ex) { Status("Could not stop research model: " + ex.Message); } }
    private async void AdapterSmokeClick(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        var voice = Voice(); await EnsureReferenceTranscript(voice,ct); if (string.IsNullOrWhiteSpace(voice.ReferenceTranscript)) throw new InvalidOperationException("No clear spoken words detected. Choose a speech reference for adapter validation.");
        Result(await Call("tts", "adapter_smoke", new { source = voice.References[0], text = voice.ReferenceTranscript }, ct)); Status("Adapter GPU validation passed. 1.7B training is now enabled.");
    });
    private void CableSetupClick(object sender, RoutedEventArgs e) => Open("https://vb-audio.com/Cable/");
    private void OpenDataClick(object sender, RoutedEventArgs e) => Open(store.Data);
    private void Open(string path)
    { try { if (auditOpen != null) auditOpen(path); else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Status("Could not open location: " + ex.Message); } }
    private async void CancelClick(object sender, RoutedEventArgs e)
    {
        if (currentJob == null || cancelling) return;
        cancelling = true; currentJob.Cancel(); Status("Stopping the active worker and retaining complete checkpoints…");
        try
        {
            StopResearchModel();
            foreach (var entry in workers.ToArray()) { await entry.Value.DisposeAsync(); workers.Remove(entry.Key); }
            Status("Cancelled. Originals and complete checkpoints remain available.");
        }
        catch (Exception ex) { Log(ex.ToString()); Status("Cancellation cleanup failed: " + ex.Message); }
        finally { cancelling = false; UpdateLiveControls(); }
    }
    private void Play(string path)
    {
        try
        {
            if (auditPlay != null) { auditPlay(path); return; }
            var state=player?.PlaybackState==PlaybackState.Playing?PlaybackStatus.Playing:player!=null?playbackStatus:PlaybackStatus.Stopped;
            var next=PlaybackTransport.Toggle(state,playbackPath,path,out bool fromBeginning);
            if(player!=null&&!fromBeginning&&string.Equals(playbackPath,path,StringComparison.OrdinalIgnoreCase))
            {
                if(next==PlaybackStatus.Paused) { player.Pause();playbackStatus=PlaybackStatus.Paused; }
                else { player.Play();playbackStatus=PlaybackStatus.Playing; }
                UpdateLiveControls();return;
            }
            StopPreview();
            playbackPath=path;playbackReader=new AudioFileReader(path);
            var enumerator=new MMDeviceEnumerator();
            try { playbackDevice=MonitorPicker.SelectedItem is AudioDevice selected?enumerator.GetDevice(selected.Id):enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia); }
            finally { enumerator.Dispose(); }
            player=new WasapiOut(playbackDevice,AudioClientShareMode.Shared,true,50);
            var current=player;current.PlaybackStopped+=(_,_)=>
            {
                if(playbackStopping||!ReferenceEquals(current,player)||playbackReader==null||playbackReader.Position<playbackReader.Length)return;
                Dispatcher.BeginInvoke(()=>
                {
                    if(!ReferenceEquals(current,player)||playbackReader==null)return;
                    playbackReader.Position=0;playbackStatus=PlaybackTransport.End();current.Dispose();player=null;playbackDevice?.Dispose();playbackDevice=null;
                    UpdateLiveControls();
                });
            };
            player.Init(playbackReader);player.Play();playbackStatus=PlaybackStatus.Playing;UpdateLiveControls();
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    private void PlayTtsClick(object sender,RoutedEventArgs e)
    { if(lastOutput!=null&&File.Exists(lastOutput))Play(lastOutput);else Status("Generate speech first, then play the saved result here."); }
    private void PlayResultClick(object sender, RoutedEventArgs e) { if (lastOutput != null && !audio.IsRecording) Play(lastOutput); else Status("Generate or finish recording a result first."); }
    private void StopPreview()
    {
        playbackStopping=true;
        try { player?.Stop();player?.Dispose();playbackReader?.Dispose();playbackDevice?.Dispose(); }
        finally { player=null;playbackReader=null;playbackDevice=null;playbackPath=null;playbackStatus=PlaybackTransport.Stop();playbackStopping=false;PreviewSignal.Position=0;UpdateLiveControls(); }
    }
    private void StopPreviewClick(object sender, RoutedEventArgs e) { try { StopPreview(); StopComparisonPlayback(true); Status("Preview stopped."); } catch (Exception ex) { Status("Could not stop preview: " + ex.Message); } }
    private void ExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
        if (lastOutput == null || audio.IsRecording) { Status("Generate or finish recording a result first."); return; }
        var dialog = new SaveFileDialog { Filter = "WAV audio|*.wav", FileName = Path.GetFileName(lastOutput) };
        string? destination = auditExport != null ? auditExport(lastOutput) : dialog.ShowDialog(this) == true ? dialog.FileName : null;
        if (destination != null) { if (!string.Equals(Path.GetFullPath(lastOutput), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) File.Copy(lastOutput, destination, true); Status("Audio exported: " + destination); }
        }
        catch (Exception ex) { Status("Export failed: " + ex.Message); }
    }
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    private bool hotkeysRegistered;
    private void RegisterHotkeys(object? sender, EventArgs e)
    {
        if(hotkeysRegistered)return;hotkeysRegistered=true;
        var handle = new WindowInteropHelper(this).Handle;
        var conflicts = new List<string>();
        if (!RegisterHotKey(handle, 1, 0x4003, 0x4D)) conflicts.Add("Ctrl+Alt+M");
        if (!RegisterHotKey(handle, 2, 0x4003, 0x42)) conflicts.Add("Ctrl+Alt+B");
        for (int i = 1; i <= 9; i++) if (!RegisterHotKey(handle, 10 + i, 0x4003, (uint)(0x30 + i))) conflicts.Add($"Ctrl+Alt+{i}");
        HotkeyReport.Text = conflicts.Count == 0 ? "Global hotkeys registered." : "Hotkeys unavailable (already in use): " + string.Join(", ", conflicts) + ". Buttons remain available.";
        HwndSource.FromHwnd(handle)?.AddHook((IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (message == 0x0312)
            {
                int id = w.ToInt32(); handled = true;
                if (id == 1) MuteClick(null, new RoutedEventArgs());
                if (id == 2 && !audio.IsRunning && !audio.IsStopping && currentJob == null && !cancelling) BypassEnabled.IsChecked = BypassEnabled.IsChecked != true;
                if (id is >= 11 and <= 19 && !audio.IsRunning && !audio.IsStopping && currentJob == null && !cancelling)
                    VoicePicker.SelectedItem = store.Voices.Where(v => v.Favorite).OrderBy(v => v.Name).ElementAtOrDefault(id - 11) ?? VoicePicker.SelectedItem;
            }
            return IntPtr.Zero;
        });
    }
    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return; e.Cancel = true; if (closing) return; closing = true;
        IsEnabled = false;
        try
        {
            currentJob?.Cancel(); meters.Stop(); StopResearchModel(); StopPreview();
            StopComparisonPlayback(false);await StopLive();
            foreach (var worker in workers.Values.ToArray()) await worker.DisposeAsync();
            store.Save();
        }
        catch (Exception ex) { Log("Shutdown cleanup: " + ex.Message); }
        finally
        {
            var handle = new WindowInteropHelper(this).Handle;
            for (int id = 1; id <= 19; id++) UnregisterHotKey(handle, id);
            closed = true;
            // Let WPF finish the cancelled Closing event before re-entering Close.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Close));
        }
    }
}

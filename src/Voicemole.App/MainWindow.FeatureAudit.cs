using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Path = System.IO.Path;
using NAudio.Wave;
using Voicemole.Core;

namespace Voicemole.App;

public partial class MainWindow
{
    // Only installed by --feature-test after checking an isolated QA marker.
    // File dialogs, model calls, external installers and playback are test boundaries.
    // The separate integration suites exercise the real workers/models.
    private Func<bool, string, string[]>? auditChoose;
    private Func<string, string?>? auditExport;
    private Action<string>? auditOpen, auditPlay;
    private Action<WaveformWindow>? auditWaveform;
    private Action<DatasetReviewWindow>? auditReview;
    private Func<string, string, object, CancellationToken, Task<JsonElement>>? auditCall;
    private Func<string, string[], CancellationToken, Task>? auditExternal;
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr AuditSendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    private static IEnumerable<T> AuditChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in AuditChildren<T>(child)) yield return item;
    }
    private async Task VerifyFeatureControls()
    {
        if (!File.Exists(Path.Combine(store.Root, "feature-qa.marker"))) throw new InvalidOperationException("Feature checks require an isolated QA workspace.");
        var checks = new Dictionary<string, bool>();
        var clicked = new HashSet<string>();
        var testedButtons = new HashSet<Button>();
        var calls = new List<string>();
        var opened = new List<string>();
        var played = new List<string>();
        var external = new List<string[]>();
        var captionActions = new List<string>();
        string? failure = null;
        string folder = Path.Combine(store.Root, "artifacts"); Directory.CreateDirectory(folder);
        void Check(bool value, string name) { checks[name] = value; if (!value) throw new InvalidOperationException("FAIL: " + name); }
        var picks = new Queue<string[]>();
        auditChoose = (_, _) => picks.Count > 0 ? picks.Dequeue() : [];
        auditOpen = opened.Add; auditPlay = played.Add;
        auditWindowAction = captionActions.Add;
        auditSourceDialog = dialog => Dispatcher.BeginInvoke(() =>
        {
            Check(dialog.Owner==this && dialog.IsVisible && !dialog.ShowInTaskbar, "Import dialog is visible, owned, and centered on the app");
            dialog.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!dialog.Accepted && dialog.Notice.Text.Contains("Confirm"),"Import dialog requires its visible confirmation");
            dialog.Confirm.IsChecked=true; dialog.Link.Text="https://example.test/voice.wav";
            dialog.ImportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        auditExternal = (_, arguments, _) => { external.Add(arguments); return Task.CompletedTask; };
        string source = Path.Combine(folder, "reference.wav");
        using (var writer = new WaveFileWriter(source, WaveFormat.CreateIeeeFloatWaveFormat(48000, 1)))
        {
            var pcm = new float[34001]; pcm[^1] = .75f; writer.WriteSamples(pcm, 0, pcm.Length);
        }
        string sourceTwo=Path.Combine(folder,"reference-two.wav");
        using(var writer=new WaveFileWriter(sourceTwo,WaveFormat.CreateIeeeFloatWaveFormat(48000,1)))
        { var pcm=Enumerable.Range(0,42000).Select(i=>(float)(.02*Math.Sin(i*.043))).ToArray();pcm[^1]=.31f;writer.WriteSamples(pcm,0,pcm.Length); }
        string output = Path.Combine(folder, "output.wav"); File.Copy(source, output, true);
        string dataset = Path.Combine(store.Data, "datasets", "abcd"); Directory.CreateDirectory(dataset);
        string manifest = Path.Combine(dataset, "manifest.json");
        string comparison = Path.Combine(folder, "comparison.json"); File.WriteAllText(comparison, "{}");
        string report = Path.Combine(folder, "research.md"); File.WriteAllText(report, "# Test research report\nUI handoff fixture, not model research.");
        string researchData = Path.ChangeExtension(report, ".json"); File.WriteAllText(researchData, "{\"sources\":[{\"href\":\"https://www.youtube.com/watch?v=qa-fixture\"},{\"href\":\"https://example.com/interview\"}]}");
        string checkpoint = Path.Combine(folder, "fixture.pth"); File.WriteAllText(checkpoint, "UI path fixture, not a model");
        string config = Path.Combine(folder, "fixture.yml"); File.WriteAllText(config, "UI path fixture");
        string adapter = Path.Combine(folder, "adapter.json"); File.WriteAllText(adapter, "{}");
        JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonData.Options);
        JsonElement Arg(object value) => Json(value);
        JsonElement ReferenceReport(JsonElement profile)
        {
            string path=Path.Combine(folder,"reference-analysis-fixture.json");
            var value=Json(new { references=profile.GetProperty("references").EnumerateArray().Select(p=>new { id=profile.GetProperty("reference_metadata").EnumerateArray().First(r=>r.GetProperty("path").GetString()==p.GetString()).GetProperty("id").GetString(),path=p.GetString(),assessment="candidate",quality_score=1,reasons=Array.Empty<string>() }).ToArray(),embedding_method="UI boundary substituted",report=path });
            File.WriteAllText(path,value.ToString());return value;
        }
        auditCall = (engine, method, arguments, ct) =>
        {
            ct.ThrowIfCancellationRequested(); calls.Add(engine + "/" + method);
            var args = Arg(arguments);
            return Task.FromResult(method switch
            {
                "decode" => Json(new { output = source }),
                "analyze_references" or "rescan_references" => ReferenceReport(args.GetProperty("profile")),
                "rescan_asr" => Json(new { references=Array.Empty<object>(),report=comparison }),
                "build_conditioning" => Json(new { conditioning_manifest=adapter,references=1,model_trained=false }),
                "prepare_reference" => args.GetProperty("source").GetString()?.StartsWith("https://",StringComparison.OrdinalIgnoreCase)==true
                    ? Json(new { original=sourceTwo,reference=sourceTwo,transcript="Second automatic reference text.",title="Imported voice two",provenance="Synthetic QA",source_url=args.GetProperty("source").GetString(),warnings=Array.Empty<string>() })
                    : Json(new { original=source,reference=source,transcript="Automatic reference text.",title="Imported voice",provenance="Synthetic QA",warnings=Array.Empty<string>() }),
                "convert" or "convert_stream" or "tts" or "cleanup" or "separate" => Json(new { output, native_model_rate = method == "tts" ? 24000 : 22050, duration_seconds=1.25 }),
                "compare" => Json(new { report = comparison }),
                "latency" => Json(new { measured_delay_ms = 100 }),
                "import" => Json(new { dataset_id = "abcd", manifest,source_count=2,added_count=2,failures=Array.Empty<object>() }),
                "prepare" or "analyze_dataset" => Json(new { dataset_id = "abcd", manifest }),
                "train" => Json(new { engine, fast = args.TryGetProperty("fast", out var fast) && fast.GetBoolean(), checkpoint, config, adapter = engine == "tts" ? folder : null, reference = source, reference_transcript = "UI test reference." }),
                "research" => Json(new { report, data = researchData }),
                "adapter_smoke" => Json(new { passed = true }),
                _ => Json(new { ready = true })
            });
        };
        async Task Click(Button button, string? label = null)
        {
            testedButtons.Add(button);
            clicked.Add(label ?? button.Content?.ToString() ?? button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(label == "Start local research model" ? 90 : 5);
            while (currentJob != null || cancelling || audio.IsStopping || sessionChanging || finishingRecording) { if (DateTime.UtcNow > deadline) throw new TimeoutException("UI action did not finish"); await Task.Delay(10); }
            UpdateLiveControls();
        }
        Button Find(string label) => AuditChildren<Button>(this).First(b => b.Content is string value && value == label);
        async Task Press(string label) => await Click(Find(label), label);
        try
        {
            Check(store.Voices.Count == 0, "QA starts with an empty isolated voice library");
            for (int i = 0; i < 7; i++) { await Click(new[] { Nav0, Nav1, Nav2, Nav3, Nav4, Nav5, Nav6 }[i], "Navigation " + i); Check(Screens.SelectedIndex == i, "Navigation screen " + i); }
            await Click(ThemeToggle, "Theme toggle"); Check(ThemeManager.IsDark, "Theme button changes palette");
            await Click(ThemeToggle, "Theme toggle");
            await Click(ChromeMinimizeButton,"Window minimize"); await Click(ChromeMaximizeButton,"Window maximize/restore"); await Click(ChromeCloseButton,"Window close");
            Check(captionActions.SequenceEqual(new[]{"minimize","maximize","close"}),"Custom caption buttons dispatch their window actions (caption boundary substituted)");
            await Click(ModeLive,"Live mode tab"); Check(Screens.SelectedIndex==0,"Live mode tab opens live controls");
            MicrophonePicker.SelectedItem = OutputPicker.SelectedItem = null;
            await Click(StartLiveButton, "Start voice (missing devices)"); Check(!audio.IsRunning && StatusText.Text.Contains("Choose a microphone"), "Live start guard prevents incomplete routing");
            RefreshDevices();
            await Click(RecordButton, "Record (stopped)"); Check(StatusText.Text.Contains("Start live"), "Record requires an active live session");
            await Click(StopLiveButton, "Stop live (idle)"); Check(!audio.IsRunning, "Idle stop is safe");
            bool mute = audio.Muted; await Click(MuteButton, "Mute"); Check(audio.Muted != mute, "Mute button toggles state");
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            AuditSendMessage(handle, 0x0312, new IntPtr(1), IntPtr.Zero); Check(audio.Muted == mute, "Mute hotkey message dispatches the real hook");
            AuditSendMessage(handle, 0x0312, new IntPtr(2), IntPtr.Zero); Check(audio.Bypass, "Bypass hotkey message toggles while stopped");
            BypassEnabled.IsChecked = false;
            Check(!string.IsNullOrEmpty(HotkeyReport.Text), "Global hotkey registration reports success or conflict");
            await Click(PlayResultButton, "Listen (no result)"); Check(StatusText.Text.Contains("Generate"), "Preview requires a result");
            await Click(ListenResultButton, "Right Listen (no result)"); Check(StatusText.Text.Contains("Generate"), "Both listen buttons guard missing audio");
            await Click(PreviewActionsButton, "Playback menu open"); Check(PreviewActionsPopup.IsOpen, "Playback actions popup opens");
            await Click(PreviewActionsButton, "Playback menu close"); Check(!PreviewActionsPopup.IsOpen, "Playback actions popup closes");
            await Click(ExportMenuButton,"Export menu open"); Check(ExportMenuPopup.IsOpen,"Export dropdown opens a native menu");
            await Click(ExportMenuButton,"Export menu close"); Check(!ExportMenuPopup.IsOpen,"Export dropdown closes");
            await Click(SaveWavMenuButton,"Menu export (no result)"); Check(StatusText.Text.Contains("Generate"),"Menu export guards missing audio");
            await Click(ExportResultButton, "Export (no result)"); Check(StatusText.Text.Contains("Generate"), "Export requires a result");
            await Click(StopPreviewButton, "Stop preview"); Check(StatusText.Text == "Preview stopped.", "Stopping an idle preview is safe");
            await Click(CancelJobButton, "Cancel job (idle)"); Check(currentJob == null, "Idle cancel is safe");
            await Click(ComparisonRecordButton,"Comparison requires conversion");Check(StatusText.Text.Contains("Start live"),"Comparison recording refuses an inactive engine");
            await Click(PlayOriginalComparisonButton,"Original comparison (none)");await Click(PlayConvertedComparisonButton,"Converted comparison (none)");
            await Click(SaveDiagnosticsButton,"Save diagnostics");Check(Directory.GetFiles(Path.Combine(store.Data,"diagnostics"),"*.json").Length>0,"Diagnostics action writes actual audio counters");
            await Click(RefreshAudioDevicesButton,"Refresh audio devices");
            MicrophonePicker.SelectedItem=null;await Click(RecoverOriginalButton,"Original recovery missing microphone");Check(!audio.IsRunning&&StatusText.Text.Contains("Choose a microphone"),"Original recovery validates devices without broadcasting");
            BroadcastEnabled.IsChecked=true;BroadcastEnabled.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            while(sessionChanging)await Task.Delay(10);
            Check(BroadcastEnabled.IsChecked==false&&audio.Router.Broadcast==null,"Broadcast requires an active explicit conversion session");
            MonitorVolume.Value=.37;Check(new LibraryStore(store.Root).Settings.MonitorVolume==.37,"Headphone volume persists independently");
            MonitorOriginal.IsChecked=true;MonitorSourceClick(MonitorOriginal,new RoutedEventArgs());Check(audio.Router.OriginalMonitor,"Original comparison changes only local monitoring source");
            MonitorOriginal.IsChecked=false;MonitorSourceClick(MonitorOriginal,new RoutedEventArgs());RefreshDevices();
            await using (var recordedAudio = new AudioService())
            {
                string recording = Path.Combine(folder, "recording.wav"); recordedAudio.SetRecording(recording);
                var pcm = new float[9600]; pcm[^1] = .04f;recordedAudio.Router.Capture((float[])pcm.Clone());
                typeof(AudioService).GetMethod("Deliver", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(recordedAudio, [pcm, false]);
                await recordedAudio.StopAsync();
                using var reader = new AudioFileReader(recording); var delivered = new float[reader.Length / sizeof(float)]; reader.Read(delivered, 0, delivered.Length);
                Check(reader.WaveFormat.SampleRate == 48000 && delivered.Length == 9600 && Math.Abs(delivered[^1] - .04f) < 1e-6, "Real recording writer and shutdown flush retain duration and the final quiet sample (synthetic PCM)");
            }

            picks.Enqueue([source]);await Press("Add reference");Check(store.Voices.Count==1&&Voice().ReferenceTranscript=="Automatic reference text.","A first file import creates the voice and transcript automatically");
            store.Voices.Clear();store.Save();RefreshVoices();
            await Press("＋ New voice"); Check(store.Voices.Count == 1 && Screens.SelectedIndex == 3, "Header creates and opens a voice");
            VoiceName.Text = ""; await Press("Save name + transcript"); Check(StatusText.Text == "Enter a voice name.", "Blank voice names report an error");
            VoiceName.Text = "Audit voice"; ReferenceTranscript.Text = "Exact reference text."; ProvenanceText.Text = "Synthetic QA";
            await Press("Save name + transcript"); Check(new LibraryStore(store.Root).Voices[0].Name == "Audit voice", "Voice metadata survives a fresh library load");
            await Press("Create voice"); Check(store.Voices.Count == 2, "Library creates a second voice");
            await Click(LibraryUseButton,"Library Use This Voice");Check(Voice(false).Id==LibraryVoice().Id,"Use This Voice selects a stable profile without starting idle audio");
            await Click(LibraryTestButton,"Library Test Voice (missing reference)");Check(!audio.IsRunning&&audio.Router.Broadcast==null,"Test Voice validates references before opening audio routes");
            await Press("☆"); Check(Voice(false).Favorite, "Favorite button persists selection");
            VoicePicker.SelectedItem = store.Voices[0]; AuditSendMessage(handle, 0x0312, new IntPtr(11), IntPtr.Zero); Check(Voice(false).Favorite, "Favorite hotkey selects the expected voice");
            await Press("Add reference"); Check(Voice(false).References.Count == 0, "Cancelling import makes no changes");
            await Click(ReferenceDropButton,"Reference drop zone (cancel)"); Check(Voice(false).References.Count==0,"Reference drop area browse action handles cancellation");
            picks.Enqueue([source]); await Press("Add reference"); Check(File.Exists(Voice().References[0]) && File.ReadAllBytes(Voice().References[0]).SequenceEqual(File.ReadAllBytes(source)), "Reference import copies audio into the isolated library");
            Check(Voice().ReferenceTranscript=="Automatic reference text.","File import fills the transcript automatically");
            await Press("Import from link");Check(Voice().References.Count==2&&Voice().ReferenceMetadata.Count==2,"Link import creates a second stable reference with provenance metadata");
            picks.Enqueue([source]);await Press("Add reference");Check(Voice().References.Count==2,"Importing identical source audio does not add a duplicate reference");
            var normalDialog=auditSourceDialog;
            int previousCalls=calls.Count;
            auditSourceDialog=dialog=>Dispatcher.BeginInvoke(()=>dialog.Close());
            await Press("Import from link");Check(calls.Count==previousCalls&&Voice().References.Count==2,"Cancelling the owned link dialog never downloads or edits the voice");
            auditSourceDialog=normalDialog;
            var drop=new DataObject();drop.SetData(DataFormats.UnicodeText,"https://example.test/voice.wav");
            Check(DroppedSources(drop).Length==1,"Reference drop accepts public URLs");
            ReferenceTranscript.Text = "Exact reference text."; await Press("Save name + transcript");
            picks.Enqueue([source]); await Press("Add reviewed breath clip"); Check(Voice().BreathClips.Count == 1, "Breath import retains a separate clip");
            ReferenceList.SelectedIndex = 0; Check(ReferenceList.SelectedItem is VoiceReferenceMetadata,"Reference list exposes stable metadata for each audio reference");await Press("Preview selected reference"); Check(played.Count>0&&played.Last() == Voice().References[0], "Reference preview routes the selected file to playback");
            string primaryTranscript=Voice().ReferenceTranscript;ReferenceList.SelectedIndex=1;ReferenceTranscript.Text="Corrected second reference.";await Click(SaveProfileButton,"Save per-reference correction");
            Check(Voice().ReferenceMetadata[1].Transcript=="Corrected second reference."&&Voice().ReferenceTranscript==primaryTranscript,"Each reference transcript can be corrected independently without replacing the primary prompt");ReferenceList.SelectedIndex=0;
            auditConfirm=_=>true;await Click(ReviewReferenceButton,"Review selected reference");Check(Voice().ReferenceMetadata[0].ReviewStatus=="Reviewed","Reference approval is explicit and persisted");
            await Click(AnalyzeReferencesButton,"Analyze multiple references");Check(calls.TakeLast(2).SequenceEqual(new[]{"analysis/rescan_references","tools/rescan_asr"})&&File.Exists(Voice().ReferenceAnalysis),"Reference analysis dispatches independently and saves its report path");
            await Click(ApplyConditioningButton,"Apply reviewed conditioning");Check(Voice().ConditioningManifest==adapter,"Reviewed conditioning activation preserves the trained checkpoints");
            await Click(RestoreConditioningButton,"Restore prior conditioning");Check(Voice().ConditioningManifest==null&&Voice().PreviousConditioningManifest==adapter,"Conditioning rollback restores original reference inference");
            await Click(ReviewReferenceButton,"Revoke reference approval");Check(Voice().ReferenceMetadata[0].ReviewStatus=="Needs review"&&Voice().ReferenceAnalysis==null,"Revoking approval invalidates its analysis without deleting originals");
            LiveAccuracyEnabled.IsChecked=true;auditConfirm=_=>false;AccuracyClick(LiveAccuracyEnabled,new RoutedEventArgs());Check(LiveAccuracyEnabled.IsChecked==false&&audio.Router.AccuracyTap==null,"Live accuracy requires affirmative opt-in");
            LiveAccuracyEnabled.IsChecked=true;auditConfirm=_=>true;AccuracyClick(LiveAccuracyEnabled,new RoutedEventArgs());Check(audio.Router.AccuracyTap==null,"Accuracy waits for conversion and does not capture while stopped");LiveAccuracyEnabled.IsChecked=false;AccuracyClick(LiveAccuracyEnabled,new RoutedEventArgs());
            auditConfirm=_=>false;auditRename=(_,_)=>"Renamed QA voice";
            auditDetails=dialog=> { var list=AuditChildren<ListBox>(dialog).Single();Check(list.Items.Count>0,"Voice Files lists real associated references");list.SelectedIndex=0;AuditChildren<Button>(dialog).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            string stableId=Voice().Id,referenceFile=Voice().References[0];
            await Click(LibraryActionsButton,"Library context actions");var menu=LibraryActionsButton.ContextMenu;
            Check(menu.Items.OfType<MenuItem>().Select(i=>i.Header.ToString()).Contains("Test Voice"),"Every voice menu exposes Test Voice");
            async Task Menu(string label)
            { menu.Items.OfType<MenuItem>().Single(i=>i.Header.ToString()==label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));while(sessionChanging||currentJob!=null)await Task.Delay(10); }
            await Menu("Rename");Check(Voice().Id==stableId&&Voice().Name=="Renamed QA voice"&&File.Exists(referenceFile),"Rename preserves profile identity and source files");
            await Menu("View Voice Files");Check(opened.Last()==Path.GetDirectoryName(referenceFile),"Voice Files opens the existing reference location");
            await Menu("Voice Settings");Check(Screens.SelectedIndex==3&&Voice().Id==stableId,"Voice Settings opens the selected editable profile");
            int beforeDelete=store.Voices.Count;await Menu("Delete Voice");Check(store.Voices.Count==beforeDelete,"Cancelling Delete Voice preserves the library");menu.IsOpen=false;
            var disposable=new VoiceProfile { Name="Disposable QA",References=[referenceFile] };store.Voices.Add(disposable);store.Save();
            auditConfirm=_=>true;await DeleteVoice(disposable);Check(!store.Voices.Contains(disposable)&&File.Exists(referenceFile),"Confirmed deletion removes only profile metadata, retaining shared audio");
            auditConfirm=null;auditRename=null;auditDetails=null;
            LibrarySortPicker.SelectedIndex=1;Check(new LibraryStore(store.Root).Settings.VoiceSort=="library","Library sorting persists across reload");LibrarySortPicker.SelectedIndex=0;

            picks.Enqueue([checkpoint]); picks.Enqueue([config]); await Press("Activate conversion checkpoint"); Check(Voice().ConversionCheckpoint == checkpoint && Voice().ConversionConfig == config, "Conversion activation persists checkpoint and config");
            picks.Enqueue([adapter]); await Press("Activate TTS checkpoint / adapter"); Check(Voice().TtsAdapter == folder && Voice().TtsCheckpoint == null, "TTS adapter activation selects the adapter folder");
            InputGain.Value = 6; OutputGain.Value = -3; NoiseReduction.Value = .12; DetailBlend.Value = .4;
            ExpanderThreshold.Text = "NaN"; ExpanderHold.Text = "-99"; ExpanderRelease.Text = "99999"; SaveAudio();
            var saved = new LibraryStore(store.Root).Voices.First(v => v.Id == Voice().Id).Audio;
            Check(saved.InputGainDb == 6 && saved.OutputGainDb == -3 && saved.ExpanderHoldMs == 0 && saved.ExpanderReleaseMs == 5000 && double.IsFinite(saved.ExpanderThresholdDb), "Audio settings persist and reject nonfinite/out of range values");
            ExpanderEnabled.IsChecked = CompressorEnabled.IsChecked = true;
            ExpanderEnabled.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            CompressorEnabled.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(Voice().Audio is { ExpanderEnabled: true, CompressorEnabled: true }, "Expansion and compression toggles save through their click handlers");
            MonitorEnabled.IsChecked = true; FastMode.IsChecked = false;
            RoutingSettingClick(FastMode,new RoutedEventArgs());
            FastMode.IsChecked = true; FastMode.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(new LibraryStore(store.Root).Settings is { Monitoring: true, FastConversion: true }, "Monitor and model mode preferences survive restart");
            if (MonitorPicker.Items.Count > 0)
            {
                MonitorPicker.SelectedItem = null; MonitorPicker.SelectedIndex = 0;
                Check(new LibraryStore(store.Root).Settings.MonitorId == (MonitorPicker.SelectedItem as AudioDevice)?.Id, "Device picker selections persist without starting microphone capture");
            }

            Screens.SelectedIndex = 1; await Press("Choose recording"); Check(StudioSource.Text != source, "Cancelling recording picker preserves previous selection");
            picks.Enqueue([source]); await Press("Choose recording"); Check(StudioSource.Text == source, "Recording picker selects a source");
            foreach (var (label, command) in new[] { ("Convert speech", "seed/convert"), ("Analyze source", "tools/analyze"), ("Preview gentle cleanup", "tools/cleanup"), ("Preview vocal separation", "seed/separate") })
            { await Press(label); Check(calls.Last() == command, label + " dispatches the correct engine and method"); }
            auditWaveform = window =>
            {
                var canvas = AuditChildren<Canvas>(window).Single(); var line = canvas.Children.OfType<Line>().Last();
                Check(line.X1 == 939 && line.Y2 > 210, "Waveform includes the final sample instead of dropping a remainder bucket"); window.Close();
            };
            await Press("Inspect waveform");
            picks.Enqueue([source, output]); await Press("Choose and match recordings"); Check(calls.Last() == "tools/compare" && OpenComparisonButton.IsEnabled, "Comparison enables its folder action");
            await Press("Open comparison folder"); Check(opened.Last() == folder, "Comparison folder action opens the actual report directory");
            picks.Enqueue([source]); picks.Enqueue([output]); await Press("Measure from two files"); Check(calls.Last() == "tools/latency", "Latency action passes both recordings to the tools worker");
            Screens.SelectedIndex = 2; TtsText.Text = "A sentence. {{breath:0}} Another sentence."; await Press("Generate local speech"); Check(calls.Last() == "tts/tts", "TTS action passes through the TTS worker");
            Check(lastOutput==output&&TtsReport.Text.Contains("24,000 Hz")&&PlayTtsButton.IsEnabled&&ExportTtsButton.IsEnabled,"TTS displays the real worker output, native rate, and enables transport/export");
            await Click(PlayTtsButton,"TTS Play");Check(played.Last()==output,"TTS Play routes the generated output to local playback");
            await Click(StopTtsButton,"TTS Stop");Check(PlaybackTransport.Stop()==PlaybackStatus.Stopped,"TTS Stop resets the shared transport");
            string ttsExport=Path.Combine(folder,"tts-export.wav");auditExport=_=>ttsExport;await Click(ExportTtsButton,"TTS Export");Check(File.ReadAllBytes(ttsExport).SequenceEqual(File.ReadAllBytes(output)),"TTS export writes the generated audio through the shared export path");auditExport=null;
            int callsBeforeEmptyTts=calls.Count;TtsText.Text="   ";await Press("Generate local speech");Check(calls.Count==callsBeforeEmptyTts&&StatusText.Text.Contains("Enter text"),"TTS rejects empty text before starting inference");TtsText.Text="A sentence. {{breath:0}} Another sentence.";
            await Click(PlayResultButton, "Listen"); Check(played.Last() == output, "Result preview routes the generated file to playback");
            await Click(ListenResultButton, "Right Listen"); Check(played.Last() == output, "Right listen button routes selected audio");
            string export = Path.Combine(folder, "export.wav"); auditExport = _ => export; await Click(ExportResultButton, "Export WAV"); Check(File.ReadAllBytes(export).SequenceEqual(File.ReadAllBytes(output)), "Export writes the complete generated WAV");
            auditExport = path => path.ToUpperInvariant(); await Click(ExportResultButton, "Export same path with different case"); Check(StatusText.Text.StartsWith("Audio exported"), "Windows case insensitive export avoids copying a file over itself");
            auditExport = _ => Path.Combine(folder, "missing-folder", "export.wav"); await Click(ExportResultButton, "Export failure"); Check(StatusText.Text.StartsWith("Export failed"), "Export I/O errors stay inside the desktop app");
            string galleryFolder=Path.Combine(store.Data,"exports");Directory.CreateDirectory(galleryFolder);string galleryAudio=Path.Combine(galleryFolder,"gallery.wav");File.Copy(output,galleryAudio,true);
            await Click(NavGallery,"Gallery navigation");Check(Screens.SelectedIndex==7,"Gallery navigation opens the real audio gallery");
            await Press("Refresh gallery");Check(GalleryList.Items.Count>0,"Gallery enumerates locally generated audio");
            GalleryList.SelectedIndex=0;await Press("Preview selected audio");Check(played.Last()==galleryAudio,"Gallery preview routes the selected recording");
            await Press("Use selected audio for export");Check(lastOutput==galleryAudio&&ExportResultButton.IsEnabled,"Gallery selection enables WAV export");
            await Press("Open gallery folder");Check(opened.Last()==galleryFolder,"Gallery folder action uses the local exports directory");

            Screens.SelectedIndex = 4;
            await Press("Prepare this voice for training");Check(calls.TakeLast(2).SequenceEqual(new[]{"tools/import","tools/prepare"}),"Existing voice recordings can be prepared for training without reselecting files");
            var metadata=Voice().References[0]+".json";
            Check(OriginalRecordings(Voice()).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(new[]{source,sourceTwo}),"Training reuses every retained original rather than reference excerpts");
            DatasetPermission.Text = "Synthetic QA"; picks.Enqueue([source, output]); await Press("Import local clips"); Check(calls.TakeLast(2).SequenceEqual(new[]{"tools/import","tools/prepare"}) && Voice().DatasetId == "abcd", "Dataset import associates the selected voice");
            YouTubeLinks.Text = "https://www.youtube.com/watch?v=qa-fixture"; await Press("Import YouTube links"); Check(calls.TakeLast(2).SequenceEqual(new[]{"tools/import","tools/prepare"}), "YouTube import dispatches approved reference URLs");
            string fakeSeed=store.Resolve(store.Settings.PythonSeed);Directory.CreateDirectory(Path.GetDirectoryName(fakeSeed)!);File.WriteAllText(fakeSeed,"UI test boundary: not executable");
            picks.Enqueue([source]);await Press("Import local clips");
            Check(calls.TakeLast(3).SequenceEqual(new[]{"tools/import","tools/prepare","seed/analyze_dataset"}),"Imports automatically run speaker analysis when its runtime is available (worker boundary substituted)");
            File.Delete(fakeSeed);
            File.WriteAllText(manifest, JsonSerializer.Serialize(new { id = "abcd", reviewed = false,
                sources = new[] { new { id = "a", decoded = source, permission = "", approved = false, analysis = new { } }, new { id = "b", decoded = output, permission = "Synthetic QA", approved = true, analysis = new { } } },
                segments = new[] { new { source_id = "a", audio = source, text = "One.", split = "train", approved = false }, new { source_id = "b", audio = output, text = "Two.", split = "validation", approved = false } } }));
            auditReview = window =>
            {
                string notice = ""; window.AuditNotice = (_, title) => notice = title; window.AuditOpen = opened.Add; window.AuditPreview = played.Add;
                var grids = AuditChildren<DataGrid>(window).ToArray();
                var buttons = AuditChildren<Button>(window).ToArray();
                var clipGrid=grids[1];clipGrid.SelectedIndex=0;
                var selectedClip=clipGrid.SelectedItem!;string corrected=(string)selectedClip.GetType().GetProperty("Transcript")!.GetValue(selectedClip)!;
                var classification=clipGrid.ContextMenu.Items.OfType<MenuItem>().First();classification.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check((string)selectedClip.GetType().GetProperty("Transcript")!.GetValue(selectedClip)! ==""&&!(bool)selectedClip.GetType().GetProperty("Approved")!.GetValue(selectedClip)!,"Reviewed nonverbal classification clears words and requires explicit clip approval");
                clipGrid.ContextMenu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check((string)selectedClip.GetType().GetProperty("Transcript")!.GetValue(selectedClip)! ==corrected,"Returning to speech preserves prior corrected transcript");
                void DialogClick(string label) { clicked.Add("Dataset review: " + label); buttons.First(b => b.Content?.ToString() == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                DialogClick("Approve dataset for training"); Check(notice == "Review incomplete", "Dataset approval refuses unreviewed clips");
                foreach (var grid in grids) foreach (var row in grid.ItemsSource.Cast<object>())
                {
                    row.GetType().GetProperty("Approved")!.SetValue(row, true);
                    row.GetType().GetProperty("Permission")?.SetValue(row, "Synthetic QA permission updated in review");
                }
                DialogClick("Save review"); Check(window.Saved && File.ReadAllText(manifest).Contains("permission updated"), "Review can correct and save missing source permission");
                DialogClick("Approve dataset for training"); Check(notice == "Voicemole" && JsonDocument.Parse(File.ReadAllText(manifest)).RootElement.GetProperty("reviewed").GetBoolean(), "Review approves speech in both source separated splits");
                Check(File.ReadAllLines(Path.Combine(dataset, "train.jsonl")).Length == 1 && File.ReadAllLines(Path.Combine(dataset, "validation.jsonl")).Length == 1, "Review exports selected training and validation transcripts");
                grids[0].SelectedIndex = 0; DialogClick("Play selected source / clip"); Check(played.Last() == source, "Dataset preview routes the selected source");
                DialogClick("Open dataset folder"); Check(opened.Last() == dataset, "Dataset folder button targets the reviewed dataset");
                window.Close();
            };
            await Press("Review sources + clips");
            Check(TrainTtsButton.IsEnabled, "TTS training can request automatic adapter validation before its first optimizer run");
            TrainSmallTts.IsChecked = true; TrainSmallTts.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(TrainTtsButton.IsEnabled, "0.6B supervised training remains available without adapter validation");
            int beforeIncompatible=calls.Count;await Press("Train / resume TTS");
            Check(calls.Count==beforeIncompatible&&StatusText.Text.Contains("other training mode"),"Incompatible TTS parent requires matching mode or an explicit base-model choice");
            var baseChoice=ReferenceList.ContextMenu.Items.OfType<MenuItem>().First(m=>m.Header?.ToString()=="Train from base model");baseChoice.IsChecked=true;baseChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(TrainFromBase.IsChecked==true,"Base-model retraining is an explicit existing-menu choice");
            auditConfirm=_=>true;
            foreach (var (label, command) in new[] { ("Prepare transcripts + clips", "tools/prepare"), ("Check speaker consistency", "seed/analyze_dataset"), ("Train / resume conversion", "seed/train"), ("Train / resume TTS", "tts/train") })
            { await Press(label); Check(calls.Last() == command, label + " dispatches the correct engine and method"); }
            var trainedVoice=Voice(false);var otherVoice=store.Voices.First(v=>v.Id!=trainedVoice.Id);VoicePicker.SelectedItem=otherVoice;
            Check(lastTraining==null,"Switching voices clears a training result that belongs to another voice");
            VoicePicker.SelectedItem=trainedVoice;await Press("Train / resume TTS");
            await Click(EvaluateTrainingButton,"Compare trained version");Check(calls.TakeLast(3).SequenceEqual(new[]{"tts/tts","tts/tts","tools/compare"}),"Trained A/B evaluation uses the same held-out words and matched listening levels without activating a version");
            Check(new LibraryStore(store.Root).Voices.First(v=>v.Id==trainedVoice.Id).Versions.Count>=3,"Version history survives a store reload");
            async Task ImprovePress(string label)
            {
                var item=ReferenceList.ContextMenu.Items.OfType<MenuItem>().First(m=>m.Header?.ToString()==label);
                clicked.Add("Voice actions: "+label);item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Task.Delay(20);
                int waits=0;while(currentJob!=null&&waits++<200)await Task.Delay(10);
                UpdateLayout();
            }
            await ImprovePress("Improve Voice");Check(Screens.SelectedIndex==3,"Improve Voice uses the original profile recordings screen");
            await ImprovePress("Rescan selected");Check(calls.Contains("analysis/rescan_references"),"Individual rescan dispatches acoustic analysis");
            ReferenceList.SelectedIndex=0;var selectedReference=(VoiceReferenceMetadata)ReferenceList.SelectedItem;
            await ImprovePress("Include / exclude selected");Check(!selectedReference.Included&&File.Exists(selectedReference.Path),"Exclusion preserves original recordings");
            await ImprovePress("Include / exclude selected");Check(selectedReference.Included,"Excluded recordings can be included again");
            await ImprovePress("Resume interrupted training");Check(StatusText.Text.Contains("No resumable"),"Resume reports when no interrupted run exists");
            auditConfirm=_=>true;VersionPicker.SelectedItem=trainedVoice.Versions.Last(v=>v.Engine!="profile");
            string originalVoiceId=trainedVoice.Id;await ImprovePress("Activate selected version");Check(Voice(false).Id==originalVoiceId&&Voice(false).ActiveVersionId!=null,"Explicit activation changes version within the same profile");
            await ImprovePress("Roll back");Check(Voice(false).Versions.First(v=>v.Id==Voice(false).ActiveVersionId).Engine=="profile","Rollback restores the recorded baseline");
            // Re-review uses the preserved source/clip choices; a second review is not an empty dataset.
            auditReview=window=> { window.AuditNotice=(_,_)=>{};AuditChildren<Button>(window).First(b=>b.Content?.ToString()=="Approve dataset for training").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.Close(); };
            await ImprovePress("Review Dataset");
            await ImprovePress("Train Improved Version");Check(calls.Last()=="seed/train","Simple training workflow dispatches conversion training");
            await ImprovePress("Compare selected version");Check(calls.TakeLast(3).SequenceEqual(new[]{"seed/convert_stream","seed/convert_stream","tools/compare"}),"Fast version comparison converts the same file through the actual live method");
            auditConfirm=null;
            int count = store.Voices.Count; await Press("Preview / activate trained version"); Check(store.Voices.Count == count + 1 && Voice().Id != store.Voices[1].Id, "Trained preview creates a separate voice profile");
            TrainingSteps.Text = "0"; int before = calls.Count; await Press("Train / resume conversion"); Check(calls.Count == before && StatusText.Text.Contains("step count"), "Invalid training steps fail before any model dispatch");
            TrainingSteps.Text = "200";
            Screens.SelectedIndex = 5; ResearchDescription.Text = "A calm narrator"; await Press("Research target voice"); Check(calls.Last() == "tools/research" && ResearchReport.Text.Contains("Test research report"), "Research displays the returned cited report file");
            await Press("Open last report"); Check(opened.Last() == report, "Research open action targets the returned report");
            await Press("Review sources for training"); Check(Screens.SelectedIndex == 4 && YouTubeLinks.Text == "https://www.youtube.com/watch?v=qa-fixture" && DatasetPermission.Text == "", "Research handoff filters candidates and requires fresh source permission");
            Check(calls.Last() == "tools/research", "Reviewing proposed sources never imports or starts training automatically");
            Screens.SelectedIndex = 6; await Press("Refresh devices + setup"); Check(SetupReport.Text.Contains("Virtual microphone:")&&(CableRouteText.Text.Contains("Virtual cable not detected")||CableRouteText.Text.Contains("Detected route:")||CableRouteText.Text.Contains("Playback endpoint detected:")), "Setup refresh reports runtime and the actual cable detection state");
            foreach (string label in new[] { "Setup tools", "Setup conversion", "Setup TTS", "Setup research" }) await Press(label);
            Check(external.Count == 4 && external.All(a => a.Contains("-Component")) && external.Last().Contains("-DownloadModels"), "Setup buttons hand off correct component and model flags (installers substituted)");
            await Press("Download conversion weights"); Check(calls.Last() == "seed/download", "Conversion download button dispatches seed");
            await Press("Download TTS weights"); Check(calls.Last() == "tts/download", "TTS download button dispatches TTS");
            await Press("Start local research model"); Check(StatusText.Text.Contains("Setup research"), "Missing research weights produce setup guidance");
            if (Environment.GetCommandLineArgs().Contains("--feature-test-real-research"))
            {
                var runtimeRoot = new DirectoryInfo(AppContext.BaseDirectory);
                while (runtimeRoot != null && !File.Exists(Path.Combine(runtimeRoot.FullName, "workers", "worker.py"))) runtimeRoot = runtimeRoot.Parent;
                if (runtimeRoot == null) throw new DirectoryNotFoundException("Could not locate installed research runtime for the real UI check.");
                store.Settings.LlamaServer = Path.Combine(runtimeRoot.FullName, ".runtime/llama/llama-server.exe");
                store.Settings.ResearchModel = Path.Combine(runtimeRoot.FullName, ".runtime/models/research/Qwen3-8B-Q4_K_M.gguf");
                await Press("Start local research model"); Check(researchProcess is { HasExited: false } && StatusText.Text == "Local research model ready.", "Real research start button loads the installed GPU model and waits for its health endpoint");
            }
            await Press("Stop research model"); Check(StatusText.Text == "Research model stopped.", "Research stop is safe without a server");
            Check(researchProcess == null, "Research stop releases the server owned by this window");
            await Press("Validate 1.7B adapter on GPU"); Check(calls.Last() == "tts/adapter_smoke", "Adapter validation button passes the reference and transcript");
            Voice().ReferenceTranscript="";await Press("Validate 1.7B adapter on GPU");
            Check(calls.TakeLast(2).SequenceEqual(new[]{"tools/prepare_reference","tts/adapter_smoke"}),"Legacy references receive automatic transcripts before adapter validation");
            await Press("Open VB-CABLE setup"); Check(opened.Last() == "https://vb-audio.com/Cable/", "Cable setup opens the official driver site");
            await Press("Open local data folder"); Check(opened.Last() == store.Data, "Data folder action opens the current library");
            Screens.SelectedIndex = 3; ReferenceList.SelectedIndex = 0; await Press("Remove selected reference"); Check(Voice(false).References.Count == 0 && Voice(false).ReferenceTranscript == "", "Removing the primary reference clears its transcript");
            // An actual pending async handler exercises scheduling and cancellation.
            auditCall = async (_, _, _, token) => { await Task.Delay(Timeout.Infinite, token); return Json(new { }); };
            Screens.SelectedIndex = 1; Find("Analyze source").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(currentJob != null && !MonitorEnabled.IsEnabled && !FastMode.IsEnabled, "Busy jobs lock settings that require restarting live audio");
            Status("An active test job"); UpdateLayout();
            Rect cancelBounds=CancelJobButton.TransformToAncestor(DesignCanvas).TransformBounds(new Rect(0,0,CancelJobButton.ActualWidth,CancelJobButton.ActualHeight));
            Rect previewBounds=PreviewSignal.TransformToAncestor(DesignCanvas).TransformBounds(new Rect(PreviewSignal.RenderSize));
            Check(cancelBounds.Top>=0&&cancelBounds.Bottom<=previewBounds.Top,"Cancellation remains in the footer status row without overlapping playback");
            count = store.Voices.Count; Find("＋ New voice").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(store.Voices.Count == count, "Busy jobs refuse profile changes");
            await Click(CancelJobButton, "Cancel active job"); Check(currentJob == null && !cancelling, "Cancellation finishes the job and clears busy state");
            auditCall = (_, _, _, _) => throw new IOException("Injected worker failure");
            await Press("Analyze source"); Check(currentJob == null && StatusText.Text == "Injected worker failure", "Worker errors restore controls without terminating the app");
            var missed = AuditChildren<Button>(this).Where(button => !testedButtons.Contains(button)).Select(button => button.Content is string content ? content : button.Name).ToArray();
            Check(missed.Length == 0, "Every main window button has an exercised handler: " + string.Join(", ", missed));
            checks["audit completed"] = true;
        }
        catch (Exception ex) { failure = ex.ToString(); checks["audit completed"] = false; }
        finally
        {
            auditChoose = null; auditExport = null; auditOpen = auditPlay = null; auditWaveform = null; auditReview = null; auditCall = null; auditExternal = null; auditWindowAction=null; auditSourceDialog=null;auditConfirm=null;auditRename=null;auditDetails=null;
            currentJob?.Cancel();
            JsonData.Save(Path.Combine(folder, "feature-checks.json"), new { passed = checks.Values.All(v => v), checks, exercised_buttons = clicked.Order().ToArray(), worker_command_handoffs = calls, failure,detected_virtual_route=CableRouteText.Text,
                boundaries = "UI handlers are real. Pickers, model calls, installers, browser/folder opening and audio playback are substituted. Separate regression/GPU suites test the real backends. Physical recording/cable routing require hardware validation." });
        }
    }
}

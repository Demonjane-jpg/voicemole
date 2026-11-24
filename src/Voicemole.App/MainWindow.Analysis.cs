using System.IO;
using System.Text.Json;
using System.Windows;
using Voicemole.Core;

namespace Voicemole.App;
public partial class MainWindow
{
    private CancellationTokenSource? accuracyCancellation;
    private long accuracyGeneration;
    private readonly Queue<double> accuracyScores=[];
    private readonly Queue<JsonElement> accuracyFeedback=[];
    private void ReferenceSelectionChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if(initializing||store==null||ReferenceList.SelectedItem is not VoiceReferenceMetadata entry)return;
        var voice=VoicePicker.SelectedItem as VoiceProfile;
        ReferenceTranscript.Text=voice is not null&&voice.References.FirstOrDefault()==entry.Path&&!string.IsNullOrWhiteSpace(voice.ReferenceTranscript)?voice.ReferenceTranscript:entry.Transcript;
        ProvenanceText.Text=entry.Provenance;
    }
    private async void AnalyzeReferencesClick(object sender,RoutedEventArgs e)=>await ScanReferences(null);
    private async Task ScanReferences(string[]? ids)=>await Run(async ct=>
    {
        var voice=Voice();ReferenceEntries(voice);var frozen=Snapshot(voice);
        var result=await Call("analysis","rescan_references",new { profile=frozen,reference_ids=ids },ct);
        foreach(var row in result.GetProperty("references").EnumerateArray())
        {
            var entry=voice.ReferenceMetadata.FirstOrDefault(r=>r.Id==row.GetProperty("id").GetString());if(entry==null)continue;
            string? previous=entry.LatestAnalysis;
            if(row.TryGetProperty("analysis_revision",out var revision))
            {
                entry.LatestAnalysis=revision.GetString();if(entry.LatestAnalysis!=null&&!entry.AnalysisHistory.Contains(entry.LatestAnalysis))entry.AnalysisHistory.Add(entry.LatestAnalysis);
                bool changed=false;
                if(previous!=null&&File.Exists(previous))
                { using var old=JsonDocument.Parse(File.ReadAllText(previous));changed=!row.TryGetProperty("source_sha256",out var sourceHash)||!row.TryGetProperty("sha256",out var preparedHash)||!old.RootElement.TryGetProperty("source_sha256",out var previousSource)||!old.RootElement.TryGetProperty("sha256",out var previousPrepared)||previousSource.GetString()!=sourceHash.GetString()||previousPrepared.GetString()!=preparedHash.GetString(); }
                if(changed||row.GetProperty("assessment").GetString()!="candidate") { entry.ReviewStatus="Needs review";entry.AnalysisReviewRequired=true; }
            }
        }
        // An individual scan never replaces a complete conditioning report with a partial report.
        voice.ReferenceAnalysis=ids==null?result.GetProperty("report").GetString():null;ApplyReferenceReviewToDataset(voice);store.Save();ReferenceList.Items.Refresh();
        ReferenceAnalysisReport.Text=FormatReferenceAnalysis(result);
        try
        {
            var asr=await Call("tools","rescan_asr",new { references=result.GetProperty("references") },ct);
            foreach(var row in asr.GetProperty("references").EnumerateArray())
            {
                var entry=voice.ReferenceMetadata.FirstOrDefault(r=>r.Id==row.GetProperty("id").GetString());if(entry==null)continue;
                string recognized=row.GetProperty("transcript").GetString()??"";
                if(row.TryGetProperty("asr_revision",out var asrRevision))
                { entry.LatestAsrAnalysis=asrRevision.GetString();if(entry.LatestAsrAnalysis!=null&&!entry.AsrAnalysisHistory.Contains(entry.LatestAsrAnalysis))entry.AsrAnalysisHistory.Add(entry.LatestAsrAnalysis); }
                if(row.TryGetProperty("review_required",out var required)&&required.ValueKind==JsonValueKind.True)
                { entry.AnalysisReviewRequired=true;entry.ReviewStatus="Needs review";voice.ReferenceAnalysis=null; }
                ReferenceAnalysisReport.Text+=$"\n{Path.GetFileName(entry.Path)}: {row.GetProperty("words_per_minute").GetDouble():F1} words/min; ASR confidence {row.GetProperty("mean_word_probability")}. {(entry.Transcript.Length>0&&!string.Equals(entry.Transcript.Trim(),recognized.Trim(),StringComparison.OrdinalIgnoreCase)?"Transcript disagreement: review words; corrected text retained.":"")}";
            }
            ReferenceAnalysisReport.Text+="\nVersioned ASR report: "+asr.GetProperty("report").GetString();
            ApplyReferenceReviewToDataset(voice);store.Save();ReferenceList.Items.Refresh();
        }
        catch(Exception ex) when(ex is not OperationCanceledException) { ReferenceAnalysisReport.Text+="\nTranscription confidence/pacing unavailable: "+ex.Message; }
        int remaining=result.TryGetProperty("coverage",out var coverage)&&coverage.TryGetProperty("remaining_recordings",out var count)?count.GetInt32():0;
        Status(remaining>0?$"Rescan finished; {remaining} recording(s) remain unavailable. Inspect findings and retry. Original audio, corrected words, and prior analyses retained.":"Rescan complete. Original audio, corrected words, and prior analyses retained. Review findings before training.");
    });
    private static string FormatReferenceAnalysis(JsonElement result)
    {
        var lines=new List<string>();
        if(result.TryGetProperty("coverage",out var coverage)&&coverage.TryGetProperty("complete_recordings",out var complete))
            lines.Add($"Coverage: {complete.GetInt32()}/{coverage.GetProperty("recordings").GetInt32()} complete recording(s); {coverage.GetProperty("remaining_recordings").GetInt32()} remaining. Active audio measured: {coverage.GetProperty("measured_active_seconds").GetDouble():F1}s.");
        foreach(var row in result.GetProperty("references").EnumerateArray())
        {
            string reasons=row.TryGetProperty("reasons",out var list)?string.Join(" ",list.EnumerateArray().Select(v=>v.GetString())):"";
            lines.Add($"{Path.GetFileName(row.GetProperty("path").GetString())}: {row.GetProperty("assessment").GetString()}. {reasons}");
            if(row.TryGetProperty("measurements",out var m)&&m.TryGetProperty("pitch_median_hz",out var pitch))
                lines.Add($"  Pitch median {(pitch.ValueKind==JsonValueKind.Number?pitch.GetDouble().ToString("F0")+" Hz":"uncertain")} · active audio {m.GetProperty("active_seconds").GetDouble():F1}s · noise-like detail {m.GetProperty("noise_like_detail_fraction").GetDouble():P0} (unverified nonverbal cue).");
        }
        lines.Add(result.GetProperty("embedding_method").GetString()??"");
        lines.Add("Measurements are review cues. Accent, pronunciation, emotion and verified breath labels require listening/ASR review.");
        return string.Join(Environment.NewLine,lines);
    }
    private void ReviewReferenceClick(object sender,RoutedEventArgs e)
    {
        if(audio.IsRunning||currentJob!=null) { Status("Stop live audio and finish the current job before reviewing references.");return; }
        if(ReferenceList.SelectedItem is not VoiceReferenceMetadata entry) { Status("Select a reference to review.");return; }
        if(entry.ReviewStatus=="Reviewed")
        {
            if(!ConfirmAudio("Revoke this reference's conditioning approval? Any saved conditioning using it will require review before it can run again."))return;
            entry.ReviewStatus="Needs review";entry.AnalysisReviewRequired=true;var owner=Voice(false);owner.ReferenceAnalysis=null;ApplyReferenceReviewToDataset(owner);store.Save();ReferenceList.Items.Refresh();Status("Reference approval revoked. Existing trained checkpoints were not changed.");return;
        }
        if(string.IsNullOrWhiteSpace(ProvenanceText.Text)) { Status("Record source permission/provenance before approving this reference.");return; }
        if(!ConfirmAudio("Confirm you have listened to this reference, it contains the intended speaker, and you have permission to use it for voice conditioning. Mark it reviewed?"))return;
        entry.ReviewStatus="Reviewed";entry.AnalysisReviewRequired=false;entry.Provenance=ProvenanceText.Text.Trim();
        var voice=Voice(false);entry.Transcript=ReferenceTranscript.Text.Trim();if(voice.References.FirstOrDefault()==entry.Path)voice.ReferenceTranscript=entry.Transcript;
        voice.ReferenceAnalysis=null;store.Save();ReferenceList.Items.Refresh();
        Status("Reference reviewed. Analyze the current references before activating their conditioning.");
    }
    private async void ApplyConditioningClick(object sender,RoutedEventArgs e)=>await Run(async ct=>
    {
        var voice=Voice();
        if(voice.ReferenceAnalysis==null||!File.Exists(voice.ReferenceAnalysis))throw new InvalidOperationException("Analyze the reviewed references first.");
        using var analysis=JsonDocument.Parse(File.ReadAllText(voice.ReferenceAnalysis));
        bool flagged=analysis.RootElement.GetProperty("references").EnumerateArray().Any(r=>r.TryGetProperty("speaker_similarity_estimate",out var similarity)&&similarity.ValueKind==JsonValueKind.Number&&similarity.GetDouble()<.65);
        if(flagged&&!ConfirmAudio("Speaker analysis flagged possible mismatches. This estimate can be unreliable for short, synthetic or expressive recordings. Only continue if you listened and confirmed every approved reference contains the intended voice. Include the flagged references?"))return;
        if(!ConfirmAudio("Activate reviewed multi-reference speaker conditioning for this voice? This changes reference conditioning, not trained weights. Compare the result and use Restore prior conditioning to undo it."))return;
        var result=await Call("analysis","build_conditioning",new { profile=voice,analysis=analysis.RootElement,allow_flagged=flagged },ct);
        voice.PreviousConditioningManifest=voice.ConditioningManifest;voice.ConditioningManifest=result.GetProperty("conditioning_manifest").GetString();store.Save();
        Status("Reviewed conditioning activated for the next inference session. Existing checkpoints are preserved; listening comparison is required.");
    });
    private void RestoreConditioningClick(object sender,RoutedEventArgs e)
    {
        if(audio.IsRunning||currentJob!=null) { Status("Stop live audio and finish the current job before restoring conditioning.");return; }
        var voice=Voice(false);(voice.ConditioningManifest,voice.PreviousConditioningManifest)=(voice.PreviousConditioningManifest,voice.ConditioningManifest);store.Save();
        Status(voice.ConditioningManifest==null?"Restored original single-reference conditioning.":"Restored prior reviewed conditioning. Active checkpoints were preserved.");
    }
    private async void AccuracyClick(object sender,RoutedEventArgs e)
    {
        if(LiveAccuracyEnabled.IsChecked!=true) { StopAccuracy();AccuracyStatus.Text="Live accuracy off. No live analysis audio is saved.";return; }
        if(!ConfirmAudio("Enable Live Voice Accuracy? A bounded CPU worker will compare three-second snapshots of your microphone and converted output with this voice's references. Samples remain in memory, settings are not changed, and no live audio is saved or added to training.")) { LiveAccuracyEnabled.IsChecked=false;return; }
        AccuracyStatus.Text="Enabled for converted sessions · CPU feedback only. Start Voice Changer to begin.";
        if(audio.IsRunning&&!audio.Bypass)await StartAccuracy();
    }
    private void StopAccuracy()
    {
        Interlocked.Increment(ref accuracyGeneration);
        accuracyCancellation?.Cancel();accuracyCancellation?.Dispose();accuracyCancellation=null;
        var tap=audio.Router.AccuracyTap;audio.Router.AccuracyTap=null;tap?.Stop();
    }
    private async Task StartAccuracy()
    {
        StopAccuracy();if(LiveAccuracyEnabled.IsChecked!=true||!audio.IsRunning||audio.Bypass)return;
        long generation=accuracyGeneration;var session=audio.SessionId;var voice=Voice(false);
        accuracyScores.Clear();accuracyFeedback.Clear();
        var cancellation=new CancellationTokenSource();accuracyCancellation=cancellation;var ct=cancellation.Token;
        try
        {
            AccuracyStatus.Text="Preparing target measurements on CPU; live audio continues…";
            var worker=await Worker("analysis",ct);
            var reviewed=Snapshot(voice);reviewed.References=ReferenceEntries(voice).Where(r=>r.Included&&r.ReviewStatus=="Reviewed"&&!string.IsNullOrWhiteSpace(r.Provenance)).Select(r=>r.Path).ToList();
            if(reviewed.References.Count==0)throw new InvalidOperationException("Review at least one authorized target recording in Improve Voice before enabling live feedback.");
            using(var preparation=CancellationTokenSource.CreateLinkedTokenSource(ct))
            { preparation.CancelAfter(TimeSpan.FromSeconds(20));await worker.CallAsync("analyze_references",new { profile=reviewed,save_report=false },preparation.Token); }
            ct.ThrowIfCancellationRequested();if(session!=audio.SessionId||generation!=accuracyGeneration)return;
            var tap=audio.Router.AttachAccuracy();
            AccuracyStatus.Text="Live accuracy waiting for a complete three-second snapshot · no audio saved.";
            _=Task.Run(async()=>
            {
                try
                {
                    await foreach(var snapshot in tap.Reader.ReadAllAsync(ct))
                    {
                        // Feedback may be skipped. Audio capture/playback never waits on it.
                        if(audio.InferenceP95Ms>audio.LiveBlockMs*.85)
                        { await Dispatcher.InvokeAsync(()=>AccuracyStatus.Text="Accuracy paused: inference needs more headroom. Live audio has priority.");continue; }
                        static string Encode(float[] samples)=>Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
                        using var request=CancellationTokenSource.CreateLinkedTokenSource(ct);request.CancelAfter(TimeSpan.FromSeconds(8));
                        var result=await worker.CallAsync("live_accuracy",new { source=Encode(snapshot.Source),converted=Encode(snapshot.Converted) },request.Token);
                        if(ct.IsCancellationRequested||generation!=accuracyGeneration)break;
                        await Dispatcher.InvokeAsync(()=>
                        {
                            if(generation!=accuracyGeneration)return;
                            accuracyFeedback.Enqueue(JsonSerializer.SerializeToElement(new { voice_id=voice.Id,report=result }));if(accuracyFeedback.Count>20)accuracyFeedback.Dequeue();
                            string similarity=result.TryGetProperty("speaker_similarity_estimate",out var score)&&score.ValueKind==JsonValueKind.Number?$"CPU speaker similarity estimate {score.GetDouble():F2}":"speaker similarity uncertain/unavailable";
                            if(score.ValueKind==JsonValueKind.Number&&!result.GetProperty("uncertain").GetBoolean())
                            { accuracyScores.Enqueue(score.GetDouble());if(accuracyScores.Count>5)accuracyScores.Dequeue();similarity+=$" · last {accuracyScores.Count} confident windows mean {accuracyScores.Average():F2}"; }
                            string pitch=result.TryGetProperty("pitch_difference_semitones",out var delta)&&delta.ValueKind==JsonValueKind.Number?$" · pitch versus references {delta.GetDouble():+0.0;-0.0;0} st":"";
                            string warnings=string.Join(" ",result.GetProperty("warnings").EnumerateArray().Select(v=>v.GetString()));
                            AccuracyStatus.Text=$"{similarity}{pitch}. {(result.GetProperty("uncertain").GetBoolean()?"Silence, whisper or too little voiced speech: low confidence.":warnings)} Skipped snapshots {tap.Dropped}. Feedback only; no settings changed or audio saved.";
                        });
                    }
                }
                catch(OperationCanceledException) { if(!ct.IsCancellationRequested)await Dispatcher.InvokeAsync(()=> { if(generation==accuracyGeneration)AccuracyStatus.Text="Accuracy timed out and stopped; live audio continues. Toggle accuracy off/on to retry."; }); }
                catch(Exception ex) { await Dispatcher.InvokeAsync(()=> { if(generation==accuracyGeneration)AccuracyStatus.Text="Accuracy stopped; live audio continues. "+ex.Message; }); }
                finally { tap.Stop();if(ReferenceEquals(audio.Router.AccuracyTap,tap))audio.Router.AccuracyTap=null; }
            },ct);
        }
        catch(OperationCanceledException) { if(!ct.IsCancellationRequested) { StopAccuracy();AccuracyStatus.Text="Target analysis timed out. Live audio continues; review references and retry CPU feedback later."; } }
        catch(Exception ex) { StopAccuracy();AccuracyStatus.Text="Accuracy unavailable; live conversion continues. "+ex.Message; }
    }
}

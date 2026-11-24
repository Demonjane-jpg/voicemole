using System.IO;
using System.Text.Json;
using System.Windows;

namespace Voicemole.App;
public partial class MainWindow
{
    private string? lastTrainingVoiceId;
    private async void EvaluateTrainingClick(object sender,RoutedEventArgs e)=>await Run(async ct=>
    {
        if(lastTraining==null)throw new InvalidOperationException("Train a candidate first. Existing voices and checkpoints will remain unchanged.");
        var baseline=Snapshot(Voice(false));var version=lastTraining.Value;
        string datasetPath=DatasetPath();
        if(version.TryGetProperty("training_contract",out var contract)&&File.Exists(contract.GetString()))
        {
            using var frozen=JsonDocument.Parse(File.ReadAllText(contract.GetString()!));
            baseline=JsonSerializer.Deserialize<Voicemole.Core.VoiceProfile>(frozen.RootElement.GetProperty("profile"),Voicemole.Core.JsonData.Options)!;
            datasetPath=Path.Combine(Path.GetDirectoryName(contract.GetString())!,"dataset","manifest.json");
        }
        using var json=JsonDocument.Parse(File.ReadAllText(datasetPath));
        var clip=json.RootElement.GetProperty("segments").EnumerateArray().FirstOrDefault(s=>s.GetProperty("split").GetString()=="validation"&&s.GetProperty("approved").GetBoolean());
        if(clip.ValueKind==JsonValueKind.Undefined)throw new InvalidOperationException("Approve an independent validation clip before comparing versions.");
        var candidate=JsonSerializer.Deserialize<Voicemole.Core.VoiceProfile>(JsonSerializer.Serialize(baseline,Voicemole.Core.JsonData.Options),Voicemole.Core.JsonData.Options)!;
        string engine=version.GetProperty("engine").GetString()!;JsonElement first,second;
        const int comparisonSeed=712;
        if(engine=="seed")
        {
            bool fast=version.GetProperty("fast").GetBoolean();
            if(fast) { candidate.FastConversionCheckpoint=version.GetProperty("checkpoint").GetString();candidate.FastConversionConfig=version.GetProperty("config").GetString(); }
            else { candidate.ConversionCheckpoint=version.GetProperty("checkpoint").GetString();candidate.ConversionConfig=version.GetProperty("config").GetString(); }
            string source=clip.GetProperty("audio").GetString()!;
            first=await Call("seed",fast?"convert_stream":"convert",new { source,profile=baseline,fast,seed=comparisonSeed },ct);
            second=await Call("seed",fast?"convert_stream":"convert",new { source,profile=candidate,fast,seed=comparisonSeed },ct);
        }
        else
        {
            candidate.TtsCheckpoint=version.GetProperty("checkpoint").GetString();candidate.TtsAdapter=version.GetProperty("adapter").GetString();
            string text=clip.GetProperty("text").GetString()!;
            first=await Call("tts","tts",new { text,profile=baseline,seed=comparisonSeed },ct);
            second=await Call("tts","tts",new { text,profile=candidate,seed=comparisonSeed },ct);
        }
        var matched=await Call("tools","compare",new { sources=new[]{first.GetProperty("output").GetString(),second.GetProperty("output").GetString()} },ct);
        lastComparison=matched.GetProperty("report").GetString();Result(second,TrainingReport);TrainingReport.AppendText("\nMatched A/B report: "+lastComparison+"\n01 is baseline; 02 is candidate. Listen for clarity, similarity, breaths and endings before selecting a preview. No active checkpoint was replaced.");
        if(VersionPicker.SelectedItem is Voicemole.Core.VoiceVersion saved) { saved.Comparison=lastComparison;store.Save(); }
        Status("Held-out A/B comparison ready. Use Open comparison folder in Voice Covers; the original voice remains available for rollback.");
    });
    private static string[] OriginalRecordings(Voicemole.Core.VoiceProfile voice)
    {
        return voice.References.Where(reference=>voice.ReferenceMetadata.FirstOrDefault(item=>item.Path==reference)?.Included!=false).Select(reference=>
        {
            var retained=voice.ReferenceMetadata.FirstOrDefault(item=>string.Equals(item.Path,reference,StringComparison.OrdinalIgnoreCase))?.OriginalPath;
            if(!string.IsNullOrWhiteSpace(retained)&&File.Exists(retained))return retained;
            string metadata=reference+".json";
            if(!File.Exists(metadata)&&Path.GetFileName(reference)=="reference.wav")metadata=Path.Combine(Path.GetDirectoryName(reference)!,"reference.json");
            try
            {
                if(File.Exists(metadata))
                {
                    using var json=JsonDocument.Parse(File.ReadAllText(metadata));
                    if(json.RootElement.TryGetProperty("original",out var original)&&original.ValueKind==JsonValueKind.String&&File.Exists(original.GetString()))return original.GetString()!;
                }
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(JsonException) { }
            return reference;
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private async void PrepareVoiceTrainingClick(object sender,RoutedEventArgs e)
    {
        try
        {
            var voice=Voice();var sources=OriginalRecordings(voice);
            if(!ConfirmDatasetImport())return;
            await Run(ct=>Import(sources,ct));
        }
        catch(Exception ex) { Status(ex.Message); }
    }
    private void UpdateTrainingSummary()
    {
        try
        {
            string id=DatasetId.Text.Trim();
            if(id.Length==0) { TrainingDatasetSummary.Text="No training dataset yet. Use this voice's recordings or import full recordings below.";return; }
            string path=DatasetPath();
            if(!File.Exists(path)) { TrainingDatasetSummary.Text="This voice has no saved dataset yet. Import recordings to prepare it.";return; }
            using var json=JsonDocument.Parse(File.ReadAllText(path));var data=json.RootElement;
            int sources=data.GetProperty("sources").GetArrayLength(),clips=data.GetProperty("segments").GetArrayLength();
            bool reviewed=data.GetProperty("reviewed").GetBoolean();
            bool findings=data.GetProperty("sources").EnumerateArray().Any(s=>s.TryGetProperty("analysis_review_required",out var required)&&required.ValueKind==JsonValueKind.True&&(!s.TryGetProperty("analysis_reviewed",out var accepted)||accepted.ValueKind!=JsonValueKind.True));
            TrainingDatasetSummary.Text=$"{sources} recording(s) · {clips} clip(s) · "+(findings?"Speaker findings need renewed source/clip review before training.":reviewed?"Reviewed and ready for training.":sources<2?"Add a second independent recording for training validation.":"Open Review sources + clips before training.");
        }
        catch(Exception ex) { TrainingDatasetSummary.Text="Dataset needs attention: "+ex.Message; }
    }
    private static string ImportFailures(JsonElement result)
    {
        return result.TryGetProperty("failures",out var failures)
            ? string.Join("\n",failures.EnumerateArray().Select(f=>f.GetProperty("source").GetString()+": "+f.GetProperty("error").GetString())):"";
    }
}

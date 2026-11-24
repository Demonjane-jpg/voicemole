using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Voicemole.Core;

namespace Voicemole.App;
public partial class MainWindow
{
    // The Updated build keeps its original screens and XAML. Extra operations are
    // reached through its existing Voice actions/reference context menus.
    private readonly ComboBox VersionPicker=new();
    private readonly CheckBox TrainFromBase=new();
    private void InitializeImprovementActions()
    {
        VersionPicker.SelectionChanged+=VersionSelectionChanged;
        ReferenceList.PreviewMouseRightButtonDown+=(_,e)=>
        {
            var row=ItemsControl.ContainerFromElement(ReferenceList,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row!=null)ReferenceList.SelectedItem=row.Content;
        };
        ReferenceList.ContextMenu=ImprovementMenu();
    }
    private ContextMenu ImprovementMenu()
    {
        var menu=new ContextMenu();
        void Add(string label,RoutedEventHandler handler)
        { var item=new MenuItem { Header=label };item.Click+=handler;menu.Items.Add(item); }
        Add("Improve Voice",ImproveVoiceClick);Add("Add More Recordings",AddReferenceClick);
        Add("Rescan All",AnalyzeReferencesClick);Add("Rescan selected",RescanReferenceClick);
        Add("Include / exclude selected",ToggleReferenceInclusionClick);
        Add("Review Dataset",ImproveReviewDatasetClick);Add("Train Improved Version",ImproveTrainClick);
        var versions=new MenuItem { Header="Version history" };
        versions.SubmenuOpened+=(_,e)=>
        {
            if(!ReferenceEquals(e.OriginalSource,versions))return;
            RefreshVersionPicker();versions.Items.Clear();
            foreach(var version in ((VoicePicker.SelectedItem as VoiceProfile)?.Versions??[]).OrderByDescending(v=>v.CreatedUtc))
            {
                var item=new MenuItem { Header=version.ToString(),IsCheckable=true,IsChecked=version.Id==Voice(false).ActiveVersionId };
                item.Click+=(_,_)=> { VersionPicker.SelectedItem=version;Screens.SelectedIndex=4;TrainingReport.Text=JsonSerializer.Serialize(version,JsonData.Options); };
                versions.Items.Add(item);
            }
            if(versions.Items.Count==0)versions.Items.Add(new MenuItem { Header="No trained versions yet",IsEnabled=false });
        };
        menu.Items.Add(versions);
        Add("Compare selected version",EvaluateTrainingClick);Add("Activate selected version",ActivateVersionClick);
        Add("Roll back",RollbackVersionClick);Add("Resume interrupted training",ResumeTrainingClick);
        var fromBase=new MenuItem { Header="Train from base model",IsCheckable=true,IsChecked=TrainFromBase.IsChecked==true };
        fromBase.Click+=(_,_)=>TrainFromBase.IsChecked=fromBase.IsChecked;
        menu.Items.Add(fromBase);menu.Opened+=(_,_)=>fromBase.IsChecked=TrainFromBase.IsChecked==true;
        return menu;
    }
    private void ImproveVoiceClick(object sender,RoutedEventArgs e) { Screens.SelectedIndex=3;RefreshVersionPicker(); }
    private void ImproveLibraryVoiceClick(object sender,RoutedEventArgs e)
    { if(LibraryVoiceList.SelectedItem is VoiceProfile voice)VoicePicker.SelectedItem=voice;ImproveVoiceClick(sender,e); }
    private void AdvancedSettingsClick(object sender,RoutedEventArgs e)=>Screens.SelectedIndex=0;
    private void TrainingOptionsClick(object sender,RoutedEventArgs e)=>Screens.SelectedIndex=4;
    private void ImproveReviewDatasetClick(object sender,RoutedEventArgs e)
    { if(string.IsNullOrWhiteSpace(DatasetId.Text))PrepareVoiceTrainingClick(sender,e);else ReviewDatasetClick(sender,e); }
    private async void ImproveTrainClick(object sender,RoutedEventArgs e)
    { TrainFast.IsChecked=FastMode.IsChecked;await TrainImproved(false,forceNew:true); }
    private async void RescanReferenceClick(object sender,RoutedEventArgs e)
    { if(ReferenceList.SelectedItem is VoiceReferenceMetadata entry)await ScanReferences([entry.Id]);else Status("Select a recording to rescan."); }
    private void ToggleReferenceInclusionClick(object sender,RoutedEventArgs e)
    {
        if(audio.IsRunning||currentJob!=null) { Status("Stop live audio and finish the current job before changing recordings.");return; }
        if(ReferenceList.SelectedItem is not VoiceReferenceMetadata entry)return;
        var voice=Voice(false);entry.Included=!entry.Included;voice.ReferenceAnalysis=null;
        // Existing dataset approvals cannot survive a change to its proposed source set.
        ApplyReferenceReviewToDataset(voice);
        if(voice.DatasetId!=null&&File.Exists(DatasetPath()))
        { var dataset=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(DatasetPath()))!;dataset["reviewed"]=false;JsonData.Save(DatasetPath(),dataset); }
        store.Save();ReferenceList.Items.Refresh();Status(entry.Included?"Recording included in the proposed dataset; review before training.":"Recording excluded. Original audio and existing models are retained.");
    }
    private void RefreshVersionPicker()
    {
        if(store==null||VersionPicker==null)return;
        var voice=VoicePicker.SelectedItem as VoiceProfile;
        VersionPicker.ItemsSource=voice?.Versions.OrderByDescending(v=>v.CreatedUtc).ToArray();
        VersionPicker.SelectedItem=voice?.Versions.Where(v=>v.Engine!="profile").OrderByDescending(v=>v.CreatedUtc).FirstOrDefault();
    }
    private void RestoreVersionHistory(VoiceProfile voice)
    {
        bool changed=false;
        foreach(var run in voice.TrainingRuns.Where(r=>r.Status=="running")) { run.Status="interrupted";changed=true; }
        if(voice.DatasetId!=null)
        {
            string folder=Path.Combine(store.Data,"datasets",voice.DatasetId,"training");
            if(Directory.Exists(folder))foreach(string manifest in Directory.EnumerateFiles(folder,"voice-version.json",SearchOption.AllDirectories))
            {
                if(voice.Versions.Any(v=>v.Manifest==manifest))continue;
                try { using var document=JsonDocument.Parse(File.ReadAllText(manifest));if(!document.RootElement.TryGetProperty("profile_id",out var identity)||identity.GetString()==voice.Id) { AddVersion(voice,document.RootElement.Clone(),manifest);changed=true; } }
                catch(Exception ex) when(ex is IOException or JsonException or KeyNotFoundException) { Log("Cannot load version: "+ex.Message); }
            }
        }
        lastTrainingVoiceId=voice.Id;lastTraining=voice.Versions.LastOrDefault(v=>v.Engine!="profile")?.Result;
        if(changed)store.Save();
        RefreshVersionPicker();
    }
    private void VersionSelectionChanged(object sender,SelectionChangedEventArgs e)
    { if(VersionPicker.SelectedItem is VoiceVersion version) { lastTraining=version.Result;lastTrainingVoiceId=(VoicePicker.SelectedItem as VoiceProfile)?.Id; } }
    private static VoiceProfile Snapshot(VoiceProfile voice)=>JsonSerializer.Deserialize<VoiceProfile>(JsonSerializer.Serialize(voice,JsonData.Options),JsonData.Options)!;
    private void EnsureBaseline(VoiceProfile voice)
    {
        if(voice.Versions.Any(v=>v.Engine=="profile"))return;
        var snapshot=Snapshot(voice);snapshot.Versions=[];snapshot.TrainingRuns=[];
        var baseline=new VoiceVersion { Engine="profile",Result=JsonSerializer.SerializeToElement(snapshot,JsonData.Options) };
        voice.Versions.Insert(0,baseline);voice.ActiveVersionId=baseline.Id;
    }
    private VoiceVersion AddVersion(VoiceProfile voice,JsonElement result,string? manifest=null)
    {
        string? Value(string key)=>result.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        var version=new VoiceVersion { Engine=Value("engine")??"seed",Fast=result.TryGetProperty("fast",out var fast)&&fast.ValueKind==JsonValueKind.True,
            ParentVersionId=Value("parent_version_id")??voice.ActiveVersionId,Checkpoint=Value("checkpoint"),Config=Value("config"),Adapter=Value("adapter"),Reference=Value("reference"),ReferenceTranscript=Value("reference_transcript")??"",Result=result.Clone(),Manifest=manifest??Value("version_manifest") };
        if(Value("version_id") is string id)version.Id=id;
        if(DateTime.TryParse(Value("created_utc"),out var created))version.CreatedUtc=created.ToUniversalTime();
        voice.Versions.Add(version);return version;
    }
    private async void ResumeTrainingClick(object sender,RoutedEventArgs e)
    {
        var run=Voice(false).TrainingRuns.LastOrDefault(r=>r.Status is "interrupted" or "failed" or "cancelled");
        if(run?.Request==null) { Status("No resumable saved run for this voice.");return; }
        await TrainImproved(run.Engine=="tts",run);
    }
    private async Task TrainImproved(bool tts,VoiceTrainingRun? resume=null,bool forceNew=false)
    {
        await Run(async ct=>
        {
            int steps=resume?.Request is JsonElement savedRequest?savedRequest.GetProperty("steps").GetInt32():Steps();
            var owner=Voice(false);ApplyReferenceReviewToDataset(owner);EnsureBaseline(owner);var frozen=Snapshot(owner);frozen.Versions=[];frozen.TrainingRuns=[];
            if(resume==null&&!forceNew&&TrainFromBase.IsChecked!=true)
            {
                var prior=owner.TrainingRuns.LastOrDefault(r=>r.Engine==(tts?"tts":"seed")&&r.Status is "interrupted" or "failed" or "cancelled");
                if(prior?.Request is JsonElement request&&request.GetProperty("dataset_id").GetString()==(frozen.DatasetId??DatasetId.Text.Trim())&&request.GetProperty("steps").GetInt32()==steps&&request.GetProperty("fast").GetBoolean()==(TrainFast.IsChecked==true)&&request.GetProperty("small").GetBoolean()==(TrainSmallTts.IsChecked==true)&&request.GetProperty("profile").GetProperty("active_version_id").GetString()==owner.ActiveVersionId)
                { resume=prior;TrainingReport.Text="Resuming the saved run with its original profile, optimizer state, and dataset contract. Changed data/configuration will be rejected before training."; }
            }
            var run=resume??new VoiceTrainingRun { Engine=tts?"tts":"seed" };
            if(resume==null)
            {
                if(TrainFromBase.IsChecked==true) { frozen.ConversionCheckpoint=frozen.FastConversionCheckpoint=frozen.ConversionConfig=frozen.FastConversionConfig=frozen.TtsCheckpoint=frozen.TtsAdapter=null; }
                string? parent=tts?(TrainSmallTts.IsChecked==true?frozen.TtsCheckpoint:frozen.TtsAdapter):(TrainFast.IsChecked==true?frozen.FastConversionCheckpoint:frozen.ConversionCheckpoint);
                if(tts&&parent==null&&(frozen.TtsCheckpoint!=null||frozen.TtsAdapter!=null))throw new InvalidOperationException("The selected TTS parent belongs to the other training mode. Choose the matching mode, or explicitly select Train from base model in Voice actions.");
                if(parent==null&&!ConfirmAudio("This run will fine-tune the engine's pretrained base model with fresh optimizer state because no matching trained parent is selected. Approved recordings will be frozen for this run, and existing checkpoints will be retained. Start training?"))return;
                run.Request=JsonSerializer.SerializeToElement(new { dataset_id=frozen.DatasetId??DatasetId.Text.Trim(),steps,fast=TrainFast.IsChecked==true,small=TrainSmallTts.IsChecked==true,profile=frozen,run_id=run.Id },JsonData.Options);
                owner.TrainingRuns.Add(run);
            }
            run.Status="running";run.Error=null;run.FinishedUtc=null;store.Save();
            try
            {
                var dispatch=System.Text.Json.Nodes.JsonNode.Parse(run.Request!.Value.GetRawText())!;
                dispatch["current_profile"]=JsonSerializer.SerializeToNode(Snapshot(owner),JsonData.Options);
                var result=await Call(run.Engine,"train",JsonSerializer.SerializeToElement(dispatch,JsonData.Options),ct);
                if(result.TryGetProperty("training_contract",out var contract))run.Contract=contract.GetString();
                run.Status="complete";run.FinishedUtc=DateTime.UtcNow;lastTraining=result.Clone();lastTrainingVoiceId=owner.Id;AddVersion(owner,result);store.Save();RefreshVersionPicker();Result(result,TrainingReport);
                Status("Improved version saved. Compare before explicitly activating it; the current model is unchanged.");
            }
            catch(Exception ex) { run.Status=ex is OperationCanceledException?"cancelled":"failed";run.Error=ex.Message;run.FinishedUtc=DateTime.UtcNow;store.Save();throw; }
        });
    }
    private void ApplyReferenceReviewToDataset(VoiceProfile voice)
    {
        if(voice.DatasetId==null||!File.Exists(DatasetPath()))return;
        var data=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(DatasetPath()))!;bool changed=false;
        foreach(var source in data["sources"]!.AsArray())
        {
            if(source==null)continue;string? id=source["id"]?.GetValue<string>();
            bool SamePath(string a,string? b)=>!string.IsNullOrWhiteSpace(a)&&!string.IsNullOrWhiteSpace(b)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
            var clipPaths=data["segments"]?.AsArray().Where(s=>s?["source_id"]?.GetValue<string>()==id).Select(s=>s?["audio"]?.GetValue<string>()).ToArray()??[];
            var entry=voice.ReferenceMetadata.FirstOrDefault(r=>r.Sha256==id||r.DatasetSourceId==id||SamePath(r.OriginalPath,source["original"]?.GetValue<string>())||clipPaths.Any(p=>SamePath(r.Path,p)));
            if(entry==null)continue;entry.DatasetSourceId=id;
            if(source["latest_analysis"]?.GetValue<string>()!=entry.LatestAnalysis||source["reference_id"]?.GetValue<string>()!=entry.Id)
            { source["reference_id"]=entry.Id;source["latest_analysis"]=entry.LatestAnalysis;changed=true; }
            if(!entry.Included||entry.AnalysisReviewRequired||entry.ReviewStatus=="Needs review"&&entry.LatestAnalysis!=null)
            { source["approved"]=false;source["analysis_review_required"]=true;source["analysis_reviewed"]=false;data["reviewed"]=false;changed=true; }
        }
        if(changed)JsonData.Save(DatasetPath(),data);
    }
    private void ActivateVersionClick(object sender,RoutedEventArgs e)
    {
        if(audio.IsRunning||audio.IsStopping||currentJob!=null) { Status("Stop audio and finish the current job before activating a version.");return; }
        if(VersionPicker.SelectedItem is not VoiceVersion version) { Status("Select a saved version first.");return; }
        try
        {
            if(!ConfirmAudio("Activate this version after comparing its output? The previous model remains available for rollback."))return;
            var voice=Voice(false);EnsureBaseline(voice);ActivateVersion(voice,version);store.Save();RefreshVoices(voice.Id);Status("Version activated. Previous checkpoints remain available in version history.");
        }
        catch(Exception ex) { Status(ex.Message); }
    }
    private static void ActivateVersion(VoiceProfile voice,VoiceVersion version)
    {
        foreach(string? path in new[]{version.Checkpoint,version.Config,version.Adapter,version.Reference})
            if(path!=null&&!File.Exists(path)&&!Directory.Exists(path))throw new IOException("Version file is missing: "+path);
        if(version.Engine=="profile"&&version.Result is JsonElement data)
        {
            var baseline=JsonSerializer.Deserialize<VoiceProfile>(data,JsonData.Options)!;
            voice.ConversionCheckpoint=baseline.ConversionCheckpoint;voice.ConversionConfig=baseline.ConversionConfig;
            voice.FastConversionCheckpoint=baseline.FastConversionCheckpoint;voice.FastConversionConfig=baseline.FastConversionConfig;
            voice.TtsCheckpoint=baseline.TtsCheckpoint;voice.TtsAdapter=baseline.TtsAdapter;
            voice.ConditioningManifest=baseline.ConditioningManifest;
        }
        else if(version.Engine=="seed")
        { if(version.Fast) { voice.FastConversionCheckpoint=version.Checkpoint;voice.FastConversionConfig=version.Config; } else { voice.ConversionCheckpoint=version.Checkpoint;voice.ConversionConfig=version.Config; } }
        else { voice.TtsCheckpoint=version.Checkpoint;voice.TtsAdapter=version.Adapter; }
        voice.ActiveVersionId=version.Id;
    }
    private void RollbackVersionClick(object sender,RoutedEventArgs e)
    {
        if(audio.IsRunning||audio.IsStopping||currentJob!=null) { Status("Stop audio and finish the current job before rolling back.");return; }
        var voice=Voice(false);var active=voice.Versions.FirstOrDefault(v=>v.Id==voice.ActiveVersionId);
        var previous=voice.Versions.FirstOrDefault(v=>v.Id==active?.ParentVersionId)??voice.Versions.FirstOrDefault(v=>v.Engine=="profile");
        if(previous==null) { Status("No previous version is recorded for this profile.");return; }
        try { ActivateVersion(voice,previous);store.Save();RefreshVoices(voice.Id);Status("Previous version restored. Candidate checkpoints are retained."); }catch(Exception ex) { Status(ex.Message); }
    }
}

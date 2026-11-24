using System.IO;
using System.Windows;
using System.Windows.Controls;
using Voicemole.Core;

namespace Voicemole.App;
public partial class MainWindow
{
    private int workspaceMode;
    private string? previewPath;
    private Action<string>? auditWindowAction;
    private void PreviewActionsClick(object sender,RoutedEventArgs e) => PreviewActionsPopup.IsOpen = !PreviewActionsPopup.IsOpen;
    private void ExportMenuClick(object sender,RoutedEventArgs e) => ExportMenuPopup.IsOpen = !ExportMenuPopup.IsOpen;
    private void MinimizeClick(object sender,RoutedEventArgs e) { if(auditWindowAction!=null)auditWindowAction("minimize");else WindowState=WindowState.Minimized; }
    private void MaximizeClick(object sender,RoutedEventArgs e) { if(auditWindowAction!=null)auditWindowAction("maximize");else WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized; }
    private void CloseClick(object sender,RoutedEventArgs e) { if(auditWindowAction!=null)auditWindowAction("close");else Close(); }
    private void UpdateDashboard()
    {
        int index=Screens.SelectedIndex;
        if(index is >=0 and <=2) workspaceMode=index;
        (string title,string eyebrow,string description)=index switch
        {
            0 => ("Your voice, reimagined.","VOICE CHANGER","Keep the breaths, quiet details, and complete endings.\nChoose a microphone and headphones. Virtual output is optional."),
            1 => ("Your recording. A new identity.","VOICE COVERS","Convert recorded speech and compare matched performances.\nPreview, inspect, and export the complete recording."),
            2 => ("Say something new.","TEXT TO SPEECH","Create speech locally with your selected voice reference.\nKeep natural pauses and add reviewed breaths when needed."),
            3 => ("Your voice collection.","VOICE COLLECTION","Conversion and TTS use separate models under one profile.\nTraining checkpoints are activated only when you choose them."),
            4 => ("Make it unmistakably yours.","VOICE TRAINING","Keep the originals. Review sources, words, and quiet details.\nTrain conversion and TTS separately from approved material."),
            5 => ("Find your next voice.","VOICE RESEARCH","Free public search and a local research assistant.\nReview cited proposals before importing or training."),
            6 => ("Make yourself at home.","STUDIO SETTINGS","Local engines, audio routing, and your chosen appearance.\nYour voice processing stays on this PC."),
            _ => ("Your audio gallery.","AUDIO GALLERY","Generated audio and recordings saved on this PC.\nSelect a result to preview it or export a copy.")
        };
        PageHeadline.Text=title;PageEyebrow.Text=eyebrow;PageDescription.Text=description;
        if(index==4)UpdateTrainingSummary();
        bool library = index == 3;
        DynamicHeaderCopy.Opacity = 1;
        DynamicHeaderSurface.Visibility = Visibility.Collapsed;
        WorkspaceMaterial.Visibility = Visibility.Visible;
        PageHeadline.FontSize = title.Length > 26 ? 30 : 46;
        foreach(var (button,page) in new[]{(Nav3,3),(Nav4,4),(Nav5,5),(Nav6,6)})
        {
            button.SetResourceReference(Control.BackgroundProperty,!library&&index==page?"NavSelectedBrush":"EmptyBrush");
            button.SetResourceReference(Control.BorderBrushProperty,!library&&index==page?"AccentBrush":"EmptyBrush");
        }
        foreach(var (button,active) in new[] {(Nav0,index is >=0 and <=2),(NavGallery,index==7),(ModeLive,workspaceMode==0)})
        {
            button.SetResourceReference(Control.BackgroundProperty,active && !library?"NavSelectedBrush":"EmptyBrush");
            button.SetResourceReference(Control.BorderBrushProperty,active?"AccentBrush":"EmptyBrush");
            button.SetResourceReference(Control.ForegroundProperty,"InkBrush");
        }
        foreach(var (button,mode) in new[] {(Nav1,1),(Nav2,2)})
        {
            button.SetResourceReference(Control.BackgroundProperty,workspaceMode==mode?"NavSelectedBrush":"EmptyBrush");
            button.SetResourceReference(Control.BorderBrushProperty,workspaceMode==mode?"AccentBrush":"EmptyBrush");
        }
    }
    private async void RefreshPreview(string path)
    {
        if(previewPath==path)return;
        previewPath=path;
        try { await PreviewSignal.LoadAsync(path); }
        catch(Exception ex) { previewPath=null; if(!closing)Status("Could not read preview waveform: "+ex.Message); }
    }
    private static string HashFile(string path)
    {
        using var stream=File.OpenRead(path);return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }
    private static VoiceReferenceMetadata[] ReferenceEntries(VoiceProfile voice)
    {
        foreach(string path in voice.References)
            if(!voice.ReferenceMetadata.Any(entry=>string.Equals(entry.Path,path,StringComparison.OrdinalIgnoreCase)))
            {
                string digest="";try { if(File.Exists(path)&&new FileInfo(path).Length<=16*1024*1024)digest=HashFile(path); }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
                string stableId=digest.Length>0?digest:Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path))).ToLowerInvariant();
                voice.ReferenceMetadata.Add(new VoiceReferenceMetadata { Id=stableId,Path=path,Sha256=digest,
                    ReviewStatus="Existing · review recommended",Provenance=voice.Provenance });
            }
        foreach(var entry in voice.ReferenceMetadata.Where(e=>string.IsNullOrWhiteSpace(e.OriginalPath)))
        {
            string sidecar=entry.Path+".json";
            if(!File.Exists(sidecar)&&Path.GetFileName(entry.Path)=="reference.wav")sidecar=Path.Combine(Path.GetDirectoryName(entry.Path)!,"reference.json");
            try
            {
                if(!File.Exists(sidecar))continue;
                using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(sidecar));var data=json.RootElement;
                if(data.TryGetProperty("original",out var original))entry.OriginalPath=original.GetString()??"";
                if(data.TryGetProperty("source_url",out var url))entry.SourceUrl=url.GetString()??"";
                if(data.TryGetProperty("transcript",out var transcript))entry.Transcript=transcript.GetString()??"";
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        }
        return voice.ReferenceMetadata.Where(entry=>voice.References.Contains(entry.Path,StringComparer.OrdinalIgnoreCase)).ToArray();
    }
    private void RefreshGallery()
    {
        try
        {
            var folders=new[] { Path.Combine(store.Data,"exports"),Path.Combine(store.Data,"recordings") };
            GalleryList.ItemsSource=folders.Where(Directory.Exists).SelectMany(folder=>Directory.EnumerateFiles(folder,"*.wav",SearchOption.AllDirectories))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(path=>new FileInfo(path)).OrderByDescending(file=>file.LastWriteTimeUtc).Take(250).ToArray();
        }
        catch(Exception ex){Status("Could not load gallery: "+ex.Message);}
    }
    private void RefreshGalleryClick(object sender,RoutedEventArgs e)=>RefreshGallery();
    private void OpenGalleryClick(object sender,RoutedEventArgs e)
    { try { string path=Path.Combine(store.Data,"exports");Directory.CreateDirectory(path);Open(path); }catch(Exception ex){Status("Could not open gallery: "+ex.Message);} }
    private void PreviewGalleryClick(object sender,RoutedEventArgs e)
    { if(GalleryList.SelectedItem is FileInfo file)Play(file.FullName);else Status("Choose audio in the gallery first."); }
    private void SelectGalleryClick(object sender,RoutedEventArgs e)
    { if(GalleryList.SelectedItem is FileInfo file){lastOutput=file.FullName;UpdateLiveControls();Status("Selected gallery audio. Listen or export it from the playback strip.");}else Status("Choose audio in the gallery first."); }
    private async Task ImportReference(string path,CancellationToken ct)
    {
        var result=await Call("tools","prepare_reference",new { source=path, provenance=ProvenanceText.Text },ct);
        ct.ThrowIfCancellationRequested();
        var voice=VoicePicker.SelectedItem as VoiceProfile;
        string source=result.GetProperty("reference").GetString()!;
        string original=result.TryGetProperty("original",out var originalValue)?originalValue.GetString()??path:path;
        string digest=File.Exists(original)?await Task.Run(()=>HashFile(original),ct):Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.Trim()))).ToLowerInvariant();
        ct.ThrowIfCancellationRequested();
        if(voice==null)
        {
            voice=new VoiceProfile { Name=string.IsNullOrWhiteSpace(VoiceName.Text)?result.GetProperty("title").GetString()??"My voice":VoiceName.Text.Trim() };
            store.Voices.Add(voice);
        }
        string sourceUrl=result.TryGetProperty("source_url",out var urlValue)?urlValue.GetString()??"":"";
        if(voice.ReferenceMetadata.Any(item=>item.Sha256==digest||sourceUrl.Length>0&&item.SourceUrl==sourceUrl))
        { Status("This reference is already in the selected voice. Existing reference and original were kept.");return; }
        string folder=Path.Combine(store.Data,"references",voice.Id);Directory.CreateDirectory(folder);
        string target=Path.Combine(folder,digest+".wav");File.Copy(source,target);
        File.WriteAllText(target+".json",result.ToString());
        if(voice.References.Count==0) voice.ReferenceTranscript=result.GetProperty("transcript").GetString()??"";
        voice.Provenance=result.GetProperty("provenance").GetString()??"";
        voice.References.Add(target);
        voice.ReferenceAnalysis=null;
        voice.ReferenceMetadata.Add(new VoiceReferenceMetadata { Id=digest,Path=target,OriginalPath=original,Sha256=digest,SourceUrl=sourceUrl,
            Provenance=voice.Provenance,Transcript=result.GetProperty("transcript").GetString()??"",ReviewStatus="Needs review" });
        store.Save();RefreshVoices(voice.Id);
        string warnings=result.TryGetProperty("warnings",out var warning)?string.Join(" ",warning.EnumerateArray().Select(w=>w.GetString())):"";
        Status("Reference ready. AI transcript saved; corrections are optional. "+warnings);
    }
    private Action<SourceImportWindow>? auditSourceDialog;
    private SourceImportWindow? SourceDialog(bool link,string details="")
    {
        if(currentJob!=null||audio.IsRunning||audio.IsStopping||cancelling) { Status("Finish the current job and stop audio before importing.");return null; }
        var dialog=new SourceImportWindow(link,details) { Owner=this };
        auditSourceDialog?.Invoke(dialog);
        if(dialog.ShowDialog()==true) return dialog;
        Status("Import cancelled. No sources were added.");return null;
    }
    private async void ImportReferenceLinkClick(object sender,RoutedEventArgs e)
    {
        var dialog=SourceDialog(true,ProvenanceText.Text);if(dialog==null)return;
        ProvenanceText.Text=dialog.SourceDetails;
        await Run(async ct=> { foreach(string link in dialog.Links) await ImportReference(link,ct); });
    }
    private async Task EnsureReferenceTranscript(VoiceProfile voice,CancellationToken ct)
    {
        if(!string.IsNullOrWhiteSpace(voice.ReferenceTranscript))return;
        var result=await Call("tools","prepare_reference",new { source=voice.References[0],provenance=voice.Provenance },ct);
        string transcript=result.GetProperty("transcript").GetString()??"";
        if(transcript.Length==0)return; // TTS can still use speaker-only reference cloning.
        voice.References[0]=result.GetProperty("reference").GetString()!;
        voice.ReferenceTranscript=transcript;store.Save();RefreshVoices(voice.Id);
    }
    private static string[] DroppedSources(IDataObject data)
    {
        if(data.GetData(DataFormats.FileDrop) is string[] files)return files;
        if(data.GetData(DataFormats.UnicodeText) is string text)
            return Lines(text).Where(s=>Uri.TryCreate(s,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https").ToArray();
        return [];
    }
    private void ReferenceDragOver(object sender,DragEventArgs e)
    { e.Effects=DroppedSources(e.Data).Length>0&&currentJob==null&&!audio.IsRunning&&!audio.IsStopping&&!cancelling?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true; }
    private async void ReferenceDrop(object sender,DragEventArgs e)
    {
        e.Handled=true;
        var paths=DroppedSources(e.Data);
        if(paths.Length>0&&ConfirmReferenceImport(paths.Any(path=>Uri.TryCreate(path,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https")))
            await Run(async ct=> { foreach(string path in paths) await ImportReference(path,ct); });
    }
    private bool ConfirmReferenceImport(bool links)
    {
        var dialog=SourceDialog(links,ProvenanceText.Text);if(dialog==null)return false;
        ProvenanceText.Text=dialog.SourceDetails;return true;
    }
    private async void DatasetDrop(object sender,DragEventArgs e)
    {
        e.Handled=true;var sources=DroppedSources(e.Data);
        if(sources.Length>0&&ConfirmDatasetImport()) await Run(ct=>Import(sources,ct));
    }
}

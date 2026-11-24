using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;

namespace Voicemole.App;

public sealed class DatasetReviewWindow : Window
{
    private readonly JsonObject manifest;
    private readonly string path;
    private readonly List<SourceRow> sources;
    private readonly List<SegmentRow> segments;
    private readonly DataGrid sourceGrid, segmentGrid;
    private readonly TabControl tabs;
    private WaveOutEvent? player;
    private AudioFileReader? reader;
    public bool Saved { get; private set; }
    internal Action<string, string>? AuditNotice { get; set; }
    internal Action<string>? AuditPreview { get; set; }
    internal Action<string>? AuditOpen { get; set; }
    public DatasetReviewWindow(string path)
    {
        this.path = path;
        manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        sources = manifest["sources"]!.AsArray().Select(x => new SourceRow(x!.AsObject())).ToList();
        segments = manifest["segments"]!.AsArray().Select(x => new SegmentRow(x!.AsObject())).ToList();
        Title = "Review training material · Voicemole"; Width = 1160; Height = 720;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        SetResourceReference(BackgroundProperty, "BackdropBrush"); SetResourceReference(ForegroundProperty, "InkBrush");
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        var panel = new DockPanel { Margin = new Thickness(18) };
        var description = new TextBlock { Text = "Listen to each source and clip. Check speaker consistency, music, room echo, clipping, and breathing. Edit inaccurate transcripts. Only checked sources/clips are included. Nonverbal-only clips remain available as references." };
        DockPanel.SetDock(description, Dock.Top); panel.Children.Add(description);
        var actions = new WrapPanel();
        var save = new Button { Content = "Save review" }; save.Click += (_, _) => Save(false);
        var approve = new Button { Content = "Approve dataset for training" }; approve.Click += (_, _) => Save(true);
        var play = new Button { Content = "Play selected source / clip" }; play.Click += (_, _) => Play();
        var folder = new Button { Content = "Open dataset folder" }; folder.Click += (_, _) => { try { if (AuditOpen != null) AuditOpen(Path.GetDirectoryName(path)!); else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true }); } catch (Exception ex) { Notice(ex.Message, "Could not open dataset folder"); } };
        actions.Children.Add(save); actions.Children.Add(approve); actions.Children.Add(play); actions.Children.Add(folder);
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        tabs = new TabControl();
        sourceGrid = Grid(sources); segmentGrid = Grid(segments);
        segmentGrid.PreviewMouseRightButtonDown+=(_,e)=>
        { var row=ItemsControl.ContainerFromElement(segmentGrid,e.OriginalSource as DependencyObject) as DataGridRow;if(row!=null)segmentGrid.SelectedItem=row.Item; };
        var eventMenu=new ContextMenu();
        foreach(string label in new[]{"breath","whisper","laughter","sigh","other nonverbal"})
        {
            var action=new MenuItem { Header="Mark as reviewed "+label+" clip" };
            action.Click+=(_,_)=> { if(segmentGrid.SelectedItem is SegmentRow row) { segmentGrid.CommitEdit();row.MarkNonverbal(label);segmentGrid.Items.Refresh(); } };
            eventMenu.Items.Add(action);
        }
        var speech=new MenuItem { Header="Return to speech transcript" };
        speech.Click+=(_,_)=> { if(segmentGrid.SelectedItem is SegmentRow row) { row.ReturnToSpeech();segmentGrid.Items.Refresh(); } };
        eventMenu.Items.Add(speech);segmentGrid.ContextMenu=eventMenu;
        tabs.Items.Add(new TabItem { Header = "Original sources", Content = sourceGrid });
        tabs.Items.Add(new TabItem { Header = "Prepared clips + transcripts", Content = segmentGrid });
        panel.Children.Add(tabs); Content = panel;
        Closed += (_, _) => { player?.Dispose(); reader?.Dispose(); };
    }
    private static DataGrid Grid(object rows)
    {
        var grid = new DataGrid { ItemsSource = (System.Collections.IEnumerable)rows, AutoGenerateColumns = true, CanUserAddRows = false, CanUserDeleteRows = false };
        grid.SetResourceReference(ForegroundProperty, "InkBrush"); grid.SetResourceReference(BackgroundProperty, "PanelBrush");
        grid.SetResourceReference(DataGrid.RowBackgroundProperty, "InputBrush"); grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "PanelBrush");
        grid.SetResourceReference(Control.BorderBrushProperty, "LineBrush"); grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "LineBrush"); grid.SetResourceReference(DataGrid.VerticalGridLinesBrushProperty, "LineBrush");
        grid.Resources.Add(typeof(TextBlock), new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap) } });
        grid.AutoGeneratingColumn += (_, e) =>
        {
            if(e.PropertyName=="ReferenceScore") { e.Cancel=true;return; }
            if (e.PropertyName is not ("Approved" or "Transcript" or "Permission")) e.Column.IsReadOnly = true;
            e.Column.Width=e.PropertyName switch { "Approved"=>75,"Split"=>85,"Transcript"=>330,"Permission"=>280,"Observations" or "Quality"=>320,"NonverbalEvents"=>240,_=>180 };
            if(e.PropertyName=="Audio"&&e.Column is DataGridTextColumn audioColumn)
            {
                audioColumn.Binding=new System.Windows.Data.Binding("Audio") { Converter=new ReferenceFileLabel() };
                e.Column.CellStyle=new Style(typeof(DataGridCell)) { Setters={new Setter(ToolTipProperty,new System.Windows.Data.Binding("Audio"))} };
            }
        };
        return grid;
    }
    private void Play()
    {
        try
        {
        string? audio = tabs.SelectedIndex == 1 ? (segmentGrid.SelectedItem as SegmentRow)?.Audio : (sourceGrid.SelectedItem as SourceRow)?.Audio;
        if (audio == null) return;
        if (AuditPreview != null) { AuditPreview(audio); return; }
        player?.Stop(); player?.Dispose(); reader?.Dispose();
        reader = new AudioFileReader(audio); player = new WaveOutEvent(); player.Init(reader); player.Play();
        }
        catch (Exception ex) { Notice(ex.Message, "Audio preview failed"); }
    }
    private void Save(bool approve)
    {
        try
        {
            sourceGrid.CommitEdit(DataGridEditingUnit.Cell, true); sourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
            segmentGrid.CommitEdit(DataGridEditingUnit.Cell, true); segmentGrid.CommitEdit(DataGridEditingUnit.Row, true);
            foreach (var source in sources) source.Commit();
            var permittedSources = sources.Where(s => s.Approved && !string.IsNullOrWhiteSpace(s.Permission)).Select(s => s.Id).ToHashSet();
            foreach (var segment in segments) { segment.Approved &= permittedSources.Contains(segment.SourceId); segment.Commit(); }
            var chosen = segments.Where(s => s.Approved).ToArray();
            if (approve && (chosen.Length == 0 || chosen.Any(s => string.IsNullOrWhiteSpace(s.Transcript)&&!s.IsReviewedNonverbal) || !chosen.Any(s => s.Split == "train") || !chosen.Any(s => s.Split == "validation")))
                throw new InvalidOperationException("Approve speech clips with accurate transcripts in both train and validation splits first.");
            manifest["reviewed"] = approve;
            if(approve)foreach(var source in manifest["sources"]!.AsArray())if(source!["approved"]?.GetValue<bool>()==true)
            { source["analysis_reviewed"]=true;source["reviewed_analysis_revision"]=source["latest_analysis"]?.DeepClone(); }
            if(approve)foreach(var segment in manifest["segments"]!.AsArray())if(segment!["approved"]?.GetValue<bool>()==true)
            {
                using var stream=File.OpenRead(segment["audio"]!.GetValue<string>());
                segment["approved_sha256"]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
            }
            if (approve)
                foreach (var segment in manifest["segments"]!.AsArray()) segment!["ref_audio"] = chosen.Where(s => s.Split == "train").OrderByDescending(s=>s.ReferenceScore).First().Audio;
            if (approve)
                foreach (string split in new[] { "train", "validation" })
                    File.WriteAllLines(Path.Combine(Path.GetDirectoryName(path)!, split + ".jsonl"), chosen.Where(s => s.Split == split).Select(s => new JsonObject { ["audio"] = s.Audio, ["text"] = s.Transcript, ["ref_audio"] = manifest["segments"]!.AsArray().First(x => x!["audio"]!.GetValue<string>() == s.Audio)!["ref_audio"]!.GetValue<string>() }.ToJsonString()));
            string temporary = path + ".tmp"; File.WriteAllText(temporary, manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); File.Move(temporary, path, true);
            Saved = true;
            Notice(approve ? "Dataset approved. Training can now use the checked clips." : "Review saved. Prepare approved sources or continue reviewing clips.", "Voicemole");
        }
        catch (Exception ex) { Notice(ex.Message, "Review incomplete"); }
    }
    private void Notice(string message, string title) { if (AuditNotice != null) AuditNotice(message, title); else MessageBox.Show(this, message, title); }
    private sealed class SourceRow(JsonObject item)
    {
        public string Id => item["id"]!.GetValue<string>();
        public bool Approved { get; set; } = item["approved"]?.GetValue<bool>() ?? false;
        public string Audio => item["decoded"]!.GetValue<string>();
        public string Permission { get; set; } = item["permission"]?.GetValue<string>() ?? "";
        public string Observations
        {
            get
            {
                var analysis=item["analysis"];
                return $"Duration: {analysis?["duration_seconds"]?.GetValue<double>()??0:F1}s · clipped samples: {analysis?["clipped_samples"]?.GetValue<int>()??0}\n"+
                    string.Join(" ",analysis?["warnings"]?.AsArray().Select(w=>w?.GetValue<string>())??[])+
                    $" Speaker-change flags: {analysis?["speaker_consistency"]?["possible_changes"]?.AsArray().Count??0}. Detailed observations are saved in the manifest."+
                    (item["analysis_review_required"]?.GetValue<bool>()==true?" Renewed source/clip review is required before training.":"");
            }
        }
        public void Commit() { item["permission"] = Permission.Trim(); item["approved"] = Approved && !string.IsNullOrWhiteSpace(Permission); }
    }
    private sealed class SegmentRow(JsonObject item)
    {
        internal bool IsReviewedNonverbal=>item["nonverbal_reviewed"]?.GetValue<bool>()==true;
        internal void MarkNonverbal(string label)
        {
            if(!string.IsNullOrWhiteSpace(Transcript))item["retained_speech_transcript"]=Transcript;
            Transcript="";item["text"]="";item["nonverbal_reviewed"]=true;item["reviewed_event_label"]=label;
            var events=item["nonverbal_events"] as JsonArray??new JsonArray();
            if(item["nonverbal_events"]==null)item["nonverbal_events"]=events;
            var annotation=new JsonObject { ["label"]="reviewed nonverbal clip: "+label,["verified"]=true,["origin"]="explicit user classification" };
            if(item["start"]!=null)annotation["start"]=item["start"]!.DeepClone();
            if(item["end"]!=null)annotation["end"]=item["end"]!.DeepClone();
            events.Add(annotation);Approved=false;item["approved"]=false;
        }
        internal void ReturnToSpeech()
        { Transcript=item["retained_speech_transcript"]?.GetValue<string>()??Transcript;item["text"]=Transcript;item["nonverbal_reviewed"]=false;Approved=false;item["approved"]=false; }
        public string SourceId => item["source_id"]!.GetValue<string>();
        public bool Approved { get; set; } = item["approved"]?.GetValue<bool>() ?? false;
        public string Audio => item["audio"]!.GetValue<string>();
        public string Transcript { get; set; } = item["text"]?.GetValue<string>() ?? "";
        public string Split => item["split"]!.GetValue<string>();
        public string NonverbalEvents => item["nonverbal_events"] is JsonArray events
            ? string.Join("\n",events.Take(6).Select(e=>$"{e?["start"]?.GetValue<double>()??0:F2}–{e?["end"]?.GetValue<double>()??0:F2}s · {e?["label"]?.GetValue<string>()??"detail"}"))+(events.Count>6?$"\n+ {events.Count-6} more in the manifest":"")
            : "";
        public double ReferenceScore => item["quality"]?["reference_score"]?.GetValue<double>()??0;
        public string Quality
        {
            get
            {
                string text=item["quality"] is JsonObject quality?$"Words: {quality["asr_confidence"]?.GetValue<double>()??0:P0} confidence · speech: {quality["speech_seconds"]?.GetValue<double>()??0:F1}s\n"+string.Join(" ",quality["flags"]?.AsArray().Select(flag=>flag?.GetValue<string>())??[]):"Legacy clip: listen to review quality.";
                if(item["acoustic_analysis"] is JsonObject acoustic)
                { string estimate=acoustic["speaker_similarity_estimate"] is JsonValue score&&score.TryGetValue<double>(out var value)?value.ToString("F2"):"uncertain";text+=$"\nSpeaker estimate {estimate} · {(acoustic["review_required"]?.GetValue<bool>()==true?"listen to this flagged clip":"measured; listening still required")}"; }
                return text;
            }
        }
        public void Commit() { item["approved"] = Approved; item["text"] = Transcript; }
    }
}

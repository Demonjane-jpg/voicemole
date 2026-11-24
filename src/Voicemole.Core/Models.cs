using System.Text.Json;
using System.Text.Json.Serialization;

namespace Voicemole.Core;

public enum PlaybackStatus { Stopped, Playing, Paused }
public static class PlaybackTransport
{
    public static PlaybackStatus Toggle(PlaybackStatus current,string? currentPath,string requestedPath,out bool startFromBeginning)
    {
        bool same=!string.IsNullOrWhiteSpace(currentPath)&&string.Equals(currentPath,requestedPath,StringComparison.OrdinalIgnoreCase);
        if(!same||current==PlaybackStatus.Stopped) { startFromBeginning=true;return PlaybackStatus.Playing; }
        startFromBeginning=false;
        return current==PlaybackStatus.Playing?PlaybackStatus.Paused:PlaybackStatus.Playing;
    }
    public static PlaybackStatus Stop()=>PlaybackStatus.Stopped;
    public static PlaybackStatus End()=>PlaybackStatus.Stopped;
}

public sealed class AudioSettings
{
    public double InputGainDb { get; set; }
    public double OutputGainDb { get; set; }
    public double NoiseReduction { get; set; } = 0.08;
    public bool ExpanderEnabled { get; set; }
    public double ExpanderThresholdDb { get; set; } = -55;
    public double ExpanderHoldMs { get; set; } = 350;
    public double ExpanderReleaseMs { get; set; } = 500;
    public bool CompressorEnabled { get; set; }
    public double SourceDetailBlend { get; set; } = 0.25;
    public int LiveDiffusionSteps { get; set; } = 4;
    public int LiveBlockMs { get; set; } = 320;
    public bool CalibrateLiveBuffer { get; set; } = true;
}
public sealed class VoiceProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New voice";
    public bool Favorite { get; set; }
    public List<string> References { get; set; } = [];
    // Additive metadata keeps older profiles with path-only References readable.
    public List<VoiceReferenceMetadata> ReferenceMetadata { get; set; } = [];
    public string ReferenceTranscript { get; set; } = "";
    public string? ConversionCheckpoint { get; set; }
    public string? ConversionConfig { get; set; }
    public string? FastConversionCheckpoint { get; set; }
    public string? FastConversionConfig { get; set; }
    public string? TtsCheckpoint { get; set; }
    public string? TtsAdapter { get; set; }
    public string? DatasetId { get; set; }
    public string? ReferenceAnalysis { get; set; }
    public string? ConditioningManifest { get; set; }
    public string? PreviousConditioningManifest { get; set; }
    public List<VoiceVersion> Versions { get; set; } = [];
    public List<VoiceTrainingRun> TrainingRuns { get; set; } = [];
    public string? ActiveVersionId { get; set; }
    public List<string> BreathClips { get; set; } = [];
    public List<string> Capabilities { get; set; } = ["conversion", "tts-reference"];
    public AudioSettings Audio { get; set; } = new();
    public string Provenance { get; set; } = "";
    public override string ToString() => (Favorite ? "\u2605  " : "") + Name;
}
public sealed class VoiceReferenceMetadata
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Path { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Provenance { get; set; } = "";
    public string Transcript { get; set; } = "";
    public string ReviewStatus { get; set; } = "Needs review";
    public bool Included { get; set; } = true;
    public string? DatasetSourceId { get; set; }
    public string? LatestAnalysis { get; set; }
    public List<string> AnalysisHistory { get; set; } = [];
    public string? LatestAsrAnalysis { get; set; }
    public List<string> AsrAnalysisHistory { get; set; } = [];
    public bool AnalysisReviewRequired { get; set; }
    public DateTime ImportedUtc { get; set; } = DateTime.UtcNow;
    public override string ToString() => $"{System.IO.Path.GetFileName(Path)} \u00b7 {ReviewStatus}";
}
public sealed class AppSettings
{
    public string? SelectedVoiceId { get; set; }
    public string Theme { get; set; } = "Light";
    public string PythonTools { get; set; } = ".runtime/tools/Scripts/python.exe";
    public string PythonSeed { get; set; } = ".runtime/seed/Scripts/python.exe";
    public string PythonTts { get; set; } = ".runtime/tts/Scripts/python.exe";
    public string LlamaServer { get; set; } = ".runtime/llama/llama-server.exe";
    public string ResearchModel { get; set; } = ".runtime/models/research/Qwen3-8B-Q4_K_M.gguf";
    public string? MicrophoneId { get; set; }
    public string? OutputId { get; set; }
    public string? VirtualMicInputId { get; set; }
    public string? MonitorId { get; set; }
    public int SearchLimit { get; set; } = 12;
    public bool Monitoring { get; set; }
    public bool FastConversion { get; set; }
    public double MonitorVolume { get; set; } = .5;
    public bool MonitorOriginal { get; set; }
    public string VoiceSort { get; set; } = "name";
    public List<string> ConfirmedHeadphones { get; set; } = [];
}
public sealed class VoiceVersion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Engine { get; set; } = "seed";
    public bool Fast { get; set; }
    public string? ParentVersionId { get; set; }
    public string? Checkpoint { get; set; }
    public string? Config { get; set; }
    public string? Adapter { get; set; }
    public string? Reference { get; set; }
    public string ReferenceTranscript { get; set; } = "";
    public string? Manifest { get; set; }
    public string? Comparison { get; set; }
    public JsonElement? Result { get; set; }
    public override string ToString() => $"{CreatedUtc.ToLocalTime():g} \u00b7 {Engine}{(Fast ? " faster" : "")} \u00b7 {Id[..Math.Min(8,Id.Length)]}";
}
public sealed class VoiceTrainingRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Engine { get; set; } = "seed";
    public string Status { get; set; } = "running";
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public string? Contract { get; set; }
    public string? Error { get; set; }
    public JsonElement? Request { get; set; }
    public string Progress { get; set; } = "";
    public DateTime? FinishedUtc { get; set; }
}
public static class JsonData
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public static T Read<T>(string path, Func<T> fallback)
    {
        if (!File.Exists(path)) return fallback();
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? fallback(); }
        catch (JsonException)
        {
            // Keep recoverable library metadata before creating a fresh config.
            File.Copy(path, path + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json", true);
            return fallback();
        }
    }
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, true);
    }
}
public sealed class LibraryStore
{
    public string Root { get; }
    public string Data => Path.Combine(Root, "data");
    public List<VoiceProfile> Voices { get; private set; }
    public AppSettings Settings { get; }
    public LibraryStore(string root)
    {
        Root = root; Directory.CreateDirectory(Data);
        Voices = JsonData.Read(Path.Combine(Data, "voices.json"), () => new List<VoiceProfile>());
        Settings = JsonData.Read(Path.Combine(Data, "settings.json"), () => new AppSettings());
    }
    public void Save()
    {
        JsonData.Save(Path.Combine(Data, "voices.json"), Voices);
        JsonData.Save(Path.Combine(Data, "settings.json"), Settings);
    }
    public string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Root, path));
}

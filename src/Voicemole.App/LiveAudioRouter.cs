using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using Voicemole.Core;

namespace Voicemole.App;

public interface ILiveAudioSink : IDisposable
{
    string DeviceId { get; }
    double QueueMs { get; }
    float Peak { get; }
    long FramesRead { get; }
    long Underruns { get; }
    double LastReadAgeMs { get; }
    void Write(float[] samples);
    void Silence();
}

// All sample positions are on the 48 kHz session timeline, before device resampling.
// Original monitoring is a separate low-latency path; it never enters Broadcast.
public sealed class LiveAudioRouter : IDisposable
{
    private readonly object sync = new();
    private readonly List<Segment> segments = [];
    private AudioProcessor originalProcessor = new();
    private long captured, converted;
    private bool muted, failed;
    private readonly List<(long Start,long? End)> muteRanges=[];
    public AudioProcessor Processor { get; private set; } = new();
    public ILiveAudioSink? Monitor { get; private set; }
    public ILiveAudioSink? Broadcast { get; private set; }
    public bool OriginalMonitor { get; set; }
    public int ContextSamples { get; set; }
    public int AlignmentUncertaintySamples { get; set; }
    public LiveAccuracyTap? AccuracyTap { get; set; }
    public LiveAccuracyTap AttachAccuracy()
    { lock(sync) { AccuracyTap?.Stop();return AccuracyTap=new LiveAccuracyTap(captured); } }
    public long CapturedSamples { get { lock(sync) return captured; } }
    public long ConvertedSamples { get { lock(sync) return converted; } }
    public bool IsRecording { get { lock(sync) return segments.Any(s=>!s.Comparison); } }
    public bool IsComparing { get { lock(sync) return segments.Any(s=>s.Comparison); } }
    public float InputPeak { get; private set; }
    public long InputClips { get; private set; }
    public long InvalidInputSamples { get; private set; }
    public event Action<string, string>? RouteFailed;
    public bool Muted
    {
        get { lock(sync) return muted; }
        set
        {
            lock(sync)
            {
                if(muted==value)return;muted=value;
                if(value)
                {
                    if(muteRanges.Count>0&&muteRanges[^1].End==captured)muteRanges[^1]=(muteRanges[^1].Start,null);
                    else muteRanges.Add((captured,null));
                    Monitor?.Silence(); Broadcast?.Silence();
                }
                else if(muteRanges.Count>0&&muteRanges[^1].End==null)muteRanges[^1]=(muteRanges[^1].Start,captured);
            }
        }
    }
    public void Reset(AudioSettings settings)
    {
        lock(sync)
        {
            CloseAll(); captured=converted=0; ContextSamples=AlignmentUncertaintySamples=0; failed=false;
            muteRanges.Clear();if(muted)muteRanges.Add((0,null));
            Processor=new AudioProcessor { Settings=settings }; originalProcessor=new();
            InputPeak=0; InputClips=InvalidInputSamples=0;
        }
    }
    public ILiveAudioSink? SetMonitor(ILiveAudioSink? sink, bool original)
    {
        lock(sync) { var old=Monitor; Monitor=sink; OriginalMonitor=original;if(sink!=null&&original)originalProcessor=new();return old; }
    }
    public ILiveAudioSink? SetBroadcast(ILiveAudioSink? sink)
    {
        lock(sync) { var old=Broadcast; Broadcast=sink; return old; }
    }
    public void SetOriginal(bool original)
    {
        lock(sync) { if(OriginalMonitor==original)return; Monitor?.Silence(); OriginalMonitor=original;if(original)originalProcessor=new(); }
    }
    public void Capture(float[] raw)
    {
        lock(sync)
        {
            for(int i=0;i<raw.Length;i++)if(!float.IsFinite(raw[i])) { raw[i]=0;InvalidInputSamples++; }
            InputPeak=raw.Select(x=>float.IsFinite(x)?Math.Abs(x):0).DefaultIfEmpty().Max();
            InputClips+=raw.LongCount(x=>Math.Abs(x)>=.9999f);
            foreach(var segment in segments.Where(s=>s.Original!=null)) segment.WriteOriginal(raw,captured,muted);
            captured+=raw.Length;
            AccuracyTap?.Capture(muted?new float[raw.Length]:raw);
            if(OriginalMonitor && Monitor!=null && !failed)
            {
                var copy=muted?new float[raw.Length]:(float[])raw.Clone(); originalProcessor.Process(copy);
                if(muted)Array.Clear(copy); WriteRoute(true,copy);
            }
        }
    }
    public void Deliver(float[] samples, bool alreadyProcessed=false)
    {
        lock(sync)
        {
            if(!alreadyProcessed)Processor.Process(samples);
            if(muted||failed)Array.Clear(samples);
            else foreach(var range in muteRanges)
            {
                long start=range.Start+Math.Max(0,ContextSamples-AlignmentUncertaintySamples)+Processor.LatencySamples;
                long end=range.End is long stop?stop+ContextSamples+Processor.LatencySamples:long.MaxValue;
                int from=(int)Math.Clamp(start-converted,0,samples.Length),to=(int)Math.Clamp(end-converted,0,samples.Length);
                if(to>from)Array.Clear(samples,from,to-from);
            }
            if(!failed)
            {
                WriteRoute(false,samples);
                if(!OriginalMonitor)WriteRoute(true,samples);
            }
            foreach(var segment in segments.ToArray())
            {
                segment.WriteConverted(samples,converted);
                if(segment.End is long end && converted+samples.Length>=end) { segment.Close(); segments.Remove(segment); }
            }
            AccuracyTap?.Output(samples,converted,ContextSamples+Processor.LatencySamples);
            converted+=samples.Length;
            muteRanges.RemoveAll(range=>range.End is long stop&&converted>=stop+ContextSamples+Processor.LatencySamples);
        }
    }
    private void WriteRoute(bool monitor,float[] samples)
    {
        var sink=monitor?Monitor:Broadcast;
        try { sink?.Write(samples); }
        catch(Exception ex)
        {
            sink?.Silence(); if(monitor)Monitor=null;else Broadcast=null;
            // Disposal can wait for a device callback. Never do it inside the audio lock.
            if(sink!=null)_=Task.Run(sink.Dispose);
            RouteFailed?.Invoke(monitor?"headphones":"virtual microphone",ex.Message);
        }
    }
    public void Fail()
    {
        lock(sync) { failed=true;AccuracyTap?.Stop(); Monitor?.Silence(); Broadcast?.Silence(); }
    }
    public void BeginRecording(string path,string? originalPath=null)
    {
        lock(sync)
        {
            bool comparison=originalPath!=null;
            if(failed)throw new InvalidOperationException("Recover the audio session before recording.");
            if(segments.Any(s=>s.Comparison==comparison))throw new InvalidOperationException("That recording is already active or finishing.");
            segments.Add(new Segment(path,originalPath,captured,ContextSamples+Processor.LatencySamples));
        }
    }
    public Task FinishRecording(bool comparison=false)
    {
        lock(sync)
        {
            var segment=segments.FirstOrDefault(s=>s.Comparison==comparison);
            if(segment==null)return Task.CompletedTask;
            segment.End??=captured+ContextSamples+Processor.LatencySamples;
            segment.OriginalEnd??=captured;
            if(converted>=segment.End) { segment.Close();segments.Remove(segment); }
            return segment.Completion.Task;
        }
    }
    public void EndAllAtCapture()
    {
        lock(sync)foreach(var segment in segments)
        { segment.End??=captured+ContextSamples+Processor.LatencySamples; segment.OriginalEnd??=captured; }
    }
    public void Flush()
    {
        Deliver(Processor.Flush(),true);
        lock(sync)
        {
            if(OriginalMonitor && !failed)
            { var tail=originalProcessor.Flush();if(muted)Array.Clear(tail);WriteRoute(true,tail); }
        }
    }
    public void CloseAll()
    {
        lock(sync) { foreach(var segment in segments)segment.Close();segments.Clear(); }
    }
    public void Dispose() { CloseAll();SetMonitor(null,false)?.Dispose();SetBroadcast(null)?.Dispose(); }
    private sealed class Segment
    {
        public readonly WaveFileWriter Converted;
        public readonly WaveFileWriter? Original;
        public bool Comparison=>Original!=null;
        public long Start { get; }
        public long OriginalStart { get; }
        public long? End,OriginalEnd;
        public TaskCompletionSource Completion { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Segment(string path,string? original,long start,int delay)
        {
            OriginalStart=start;Start=start+delay;
            Converted=new WaveFileWriter(path,WaveFormat.CreateIeeeFloatWaveFormat(48000,1));
            try { if(original!=null)Original=new WaveFileWriter(original,Converted.WaveFormat); }
            catch { Converted.Dispose();throw; }
        }
        private static void Write(WaveFileWriter writer,float[] samples,long position,long start,long? end,bool mute=false)
        {
            int from=(int)Math.Clamp(start-position,0,samples.Length);
            int to=(int)Math.Clamp((end??long.MaxValue)-position,0,samples.Length);
            if(to<=from)return;
            if(mute) { var silence=new float[to-from];writer.WriteSamples(silence,0,silence.Length); }
            else writer.WriteSamples(samples,from,to-from);
        }
        public void WriteOriginal(float[] data,long position,bool mute)=>Write(Original!,data,position,OriginalStart,OriginalEnd,mute);
        public void WriteConverted(float[] data,long position)=>Write(Converted,data,position,Start,End);
        public void Close()
        {
            try { Converted.Dispose();Original?.Dispose();Completion.TrySetResult(); }
            catch(Exception ex) { Completion.TrySetException(ex);throw; }
        }
    }
}

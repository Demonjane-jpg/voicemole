using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Voicemole.Core;

namespace Voicemole.App;
public sealed record AudioDevice(string Id,string Name,bool IsDefault=false,bool IsHeadphones=false,bool IsVirtual=false)
{ public override string ToString()=>Name; }

public sealed class AudioService : IAsyncDisposable
{
    private WasapiCapture? capture;
    private SharedAudioRing? incoming,outgoing;
    private WorkerClient? worker;
    private CancellationTokenSource? polling;
    private Task? pump;
    private readonly SemaphoreSlim lifecycle=new(1);
    private volatile bool stopping;
    private int failureRaised;
    private long lastCapture,lastConverted;
    private long nativeClips,nativeInvalid;
    private StreamingCaptureResampler? captureResampler;
    private Action? flushCapture;
    private readonly Queue<double> captureTimings=new(),inferenceTimings=new(),deliveryTimings=new();
    private readonly object metricsLock=new();
    public LiveAudioRouter Router { get; }=new();
    public AudioProcessor Processor=>Router.Processor;
    public bool IsRunning=>capture!=null;
    public bool IsStopping=>stopping;
    public bool Muted { get=>Router.Muted;set=>Router.Muted=value; }
    public bool Bypass { get; set; }
    public bool IsRecording=>Router.IsRecording;
    public bool IsComparing=>Router.IsComparing;
    public float MicPeak=>CaptureAgeMs<500?Router.InputPeak:0;
    public long InputClips=>Math.Max(Interlocked.Read(ref nativeClips),Router.InputClips);
    public double OutputQueueMs=>Math.Max(Router.Broadcast?.QueueMs??0,Router.Monitor?.QueueMs??0);
    public double LiveBlockMs { get; private set; }
    public double ContextMs { get; private set; }
    public int InputNativeRate { get; private set; }
    public int InputChannels { get; private set; }
    public double InputQueueMs=>incoming?.Available/48d??0;
    public double CaptureAgeMs=>Age(lastCapture);
    public double ProcessingAgeMs=>Age(lastConverted);
    public string? SessionId { get; private set; }
    public string? LastError { get; private set; }
    public double InferenceMs { get; private set; }
    public double ModelSignalDelayMs { get; private set; }
    private JsonElement? modelStages;
    public JsonElement? ModelStages { get { lock(metricsLock)return modelStages; } }
    public double CaptureP95Ms { get { lock(metricsLock)return Percentile(captureTimings,.95); } }
    public double InferenceP95Ms { get { lock(metricsLock)return Percentile(inferenceTimings,.95); } }
    public double DeliveryP95Ms { get { lock(metricsLock)return Percentile(deliveryTimings,.95); } }
    public event Action<string>? Failed;
    public event Action<string>? RouteFailed;
    public AudioService()=>Router.RouteFailed+=(route,error)=>RouteFailed?.Invoke($"{route}: {error}. Select the device again to recover this route.");
    private static double Age(long stamp)=>stamp==0?double.PositiveInfinity:Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
    private static double Percentile(IEnumerable<double> values,double p)
    { var a=values.Order().ToArray();return a.Length==0?0:a[(int)Math.Min(a.Length-1,Math.Ceiling(a.Length*p)-1)]; }
    private static void Track(Queue<double> queue,double value) { queue.Enqueue(value);if(queue.Count>300)queue.Dequeue(); }
    public static List<AudioDevice> Devices(DataFlow flow)
    {
        using var enumerator=new MMDeviceEnumerator();string? defaultId=null;
        try { using var endpoint=enumerator.GetDefaultAudioEndpoint(flow,Role.Communications);defaultId=endpoint.ID; }catch(COMException) { }
        var result=new List<AudioDevice>();
        foreach(var device in enumerator.EnumerateAudioEndPoints(flow,DeviceState.Active))
        {
            using(device)
            {
                string name=device.FriendlyName;
                bool virtualDevice=new[]{"CABLE","Voicemod","VoiceMeeter","Stereo Mix","What U Hear"}.Any(s=>name.Contains(s,StringComparison.OrdinalIgnoreCase));
                bool headphones=new[]{"headphone","headset","earphone"}.Any(s=>name.Contains(s,StringComparison.OrdinalIgnoreCase));
                result.Add(new(device.ID,name,device.ID==defaultId,headphones,virtualDevice));
            }
        }
        return result;
    }
    public async Task StartAsync(string microphoneId,string? outputId,string? monitorId,WorkerClient? model,
        VoiceProfile? profile,bool fast,int diffusionSteps,CancellationToken ct)
    {
        await lifecycle.WaitAsync(ct);
        if(IsRunning||stopping) { lifecycle.Release();throw new InvalidOperationException("Wait for the previous audio session to finish."); }
        try
        {
            if(microphoneId==outputId||microphoneId==monitorId||outputId!=null&&outputId==monitorId)
                throw new InvalidOperationException("Use separate microphone, headphones, and virtual output endpoints.");
            LastError=null;failureRaised=0;lastCapture=lastConverted=0;LiveBlockMs=ContextMs=InferenceMs=ModelSignalDelayMs=0;
            nativeClips=nativeInvalid=0;captureResampler=null;flushCapture=null;InputNativeRate=InputChannels=0;
            lock(metricsLock) { modelStages=null;captureTimings.Clear();inferenceTimings.Clear();deliveryTimings.Clear(); }
            SessionId=Guid.NewGuid().ToString("N");worker=model;Router.Reset(profile?.Audio??new());
            if(!Bypass)
            {
                if(model==null||profile==null)throw new InvalidOperationException("Select a voice with an existing conversion reference.");
                incoming=new SharedAudioRing("Local\\voicemole-in-"+SessionId);outgoing=new SharedAudioRing("Local\\voicemole-out-"+SessionId);
                model.Event+=WorkerEvent;
                var calibrated=await model.CallAsync("live_start",new { session_id=SessionId,profile,fast,diffusion_steps=diffusionSteps,
                    block_ms=profile.Audio.LiveBlockMs,calibrate=profile.Audio.CalibrateLiveBuffer,input_ring=incoming.Name,output_ring=outgoing.Name },ct);
                LiveBlockMs=calibrated.GetProperty("block_ms").GetDouble();ContextMs=calibrated.GetProperty("context_delay_ms").GetDouble();
                Router.ContextSamples=(int)Math.Round(ContextMs*48);
                Router.AlignmentUncertaintySamples=calibrated.TryGetProperty("alignment_search_ms",out var search)?(int)Math.Round(search.GetDouble()*48):0;
            }
            ct.ThrowIfCancellationRequested();
            using var enumerator=new MMDeviceEnumerator();using var device=enumerator.GetDevice(microphoneId);
            capture=new WasapiCapture(device,false,10);
            InputNativeRate=capture.WaveFormat.SampleRate;InputChannels=capture.WaveFormat.Channels;
            var format=capture.WaveFormat is WaveFormatExtensible ext?ext.ToStandardWaveFormat():capture.WaveFormat;
            var input=new BufferedWaveProvider(format) { BufferDuration=TimeSpan.FromSeconds(2),ReadFully=false };
            ISampleProvider reader=new CaptureSource(input.ToSampleProvider(),()=>Interlocked.Increment(ref nativeClips),()=>Interlocked.Increment(ref nativeInvalid));
            if(reader.WaveFormat.Channels!=1)reader=new MonoProvider(reader);
            captureResampler=new StreamingCaptureResampler(reader.WaveFormat.SampleRate);
            float gainState=1;string session=SessionId;
            void ProcessCaptured(float[] chunk)
            {
                if(chunk.Length==0||session!=SessionId||Volatile.Read(ref failureRaised)!=0)return;
                Router.Capture(chunk);lastCapture=Stopwatch.GetTimestamp();
                float gain=(float)Math.Pow(10,Processor.Settings.InputGainDb/20);
                for(int i=0;i<chunk.Length;i++) { gainState+=(gain-gainState)*.001388f;chunk[i]*=gainState; }
                if(Muted)Array.Clear(chunk); // Never send newly muted speech into the model/history.
                if(Bypass)Deliver(chunk);else if(incoming?.Write(chunk)!=true)throw new IOException("Microphone queue overflow; conversion cannot keep up.");
            }
            flushCapture=()=>ProcessCaptured(captureResampler.Flush());
            capture.DataAvailable+=(_,e)=>
            {
                if(session!=SessionId||Volatile.Read(ref failureRaised)!=0)return;
                long began=Stopwatch.GetTimestamp();
                try
                {
                    input.AddSamples(e.Buffer,0,e.BytesRecorded);var buffer=new float[4096];int count;
                    while((count=reader.Read(buffer,0,buffer.Length))>0)
                    {
                        ProcessCaptured(captureResampler.Push(buffer.AsSpan(0,count).ToArray()));
                    }
                    lock(metricsLock)Track(captureTimings,Stopwatch.GetElapsedTime(began).TotalMilliseconds);
                }
                catch(Exception ex) { Fail(ex.Message); }
            };
            capture.RecordingStopped+=(_,e)=> { if(session==SessionId&&!stopping)Fail("Microphone stopped: "+(e.Exception?.Message??"device disconnected")); };
            if(outputId!=null)ConfigureBroadcast(outputId);
            if(monitorId!=null)ConfigureMonitor(monitorId,Router.OriginalMonitor,monitorVolume);
            polling=new();var token=polling.Token;
            pump=Task.Run(async()=>
            {
                try
                {
                    while(!token.IsCancellationRequested)
                    {
                        if(!Bypass&&outgoing!=null)
                        {
                            // Atomic model-block handoff: a newly attached monitor
                            // must not start from the short suffix of an 8192-frame read.
                            int blockFrames=Math.Max(1,(int)Math.Round(LiveBlockMs*48));
                            while(outgoing.Available>=blockFrames)Deliver(outgoing.Read(blockFrames));
                            if(stopping)while(outgoing.Available>0)Deliver(outgoing.Read());
                        }
                        if(!stopping&&CaptureAgeMs>3000&&lastCapture!=0)Fail("Microphone has stopped delivering audio.");
                        if(!Bypass&&!stopping&&lastCapture!=0&&ProcessingAgeMs>Math.Max(5000,LiveBlockMs*6)&&Router.CapturedSamples>48000)
                            Fail("AI processing stalled. Virtual output silenced; retry conversion or monitor your original locally.");
                        await Task.Delay(2,token);
                    }
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { Fail(ex.Message); }
            });
            lastConverted=Stopwatch.GetTimestamp();capture.StartRecording();
        }
        catch(Exception ex) { LastError=ex.Message;Router.Fail();await StopCoreAsync();throw; }
        finally { lifecycle.Release(); }
    }
    private void WorkerEvent(string name,JsonElement data)
    {
        if(data.TryGetProperty("session_id",out var session)&&session.GetString()!=SessionId)return;
        if(name=="live_metrics")
        {
            InferenceMs=data.GetProperty("inference_ms").GetDouble();lock(metricsLock)Track(inferenceTimings,InferenceMs);
            if(data.TryGetProperty("stages",out var stages))
            { lock(metricsLock)modelStages=stages.Clone();if(stages.TryGetProperty("signal_delay_ms",out var delay))ModelSignalDelayMs=delay.GetDouble(); }
        }
        if(name is "live_error" or "disconnected")Fail(data.TryGetProperty("error",out var error)?error.GetString()??"AI worker failed":"AI worker failed");
    }
    private float monitorVolume=.5f;
    public void SetMonitorVolume(double value)
    { monitorVolume=(float)Math.Clamp(double.IsFinite(value)?value:.5,0,1);if(Router.Monitor is WasapiSink sink)sink.Volume=monitorVolume; }
    public void ConfigureMonitor(string? deviceId,bool original,double volume)
    {
        SetMonitorVolume(volume);
        if(deviceId!=null&&deviceId==Router.Broadcast?.DeviceId)throw new InvalidOperationException("Headphones and virtual microphone must use separate endpoints.");
        if(deviceId==Router.Monitor?.DeviceId&&deviceId!=null&&Router.Monitor is WasapiSink { IsFailed:false }) { Router.SetOriginal(original);return; }
        var next=deviceId==null?null:new WasapiSink(deviceId,monitorVolume,message=>RouteFailed?.Invoke("Headphones: "+message),Bypass?10:40);
        var old=Router.SetMonitor(next,original);old?.Dispose();
    }
    public void ConfigureBroadcast(string? deviceId)
    {
        if(deviceId!=null&&deviceId==Router.Monitor?.DeviceId)throw new InvalidOperationException("Choose a virtual microphone output, separate from headphones.");
        if(deviceId==Router.Broadcast?.DeviceId&&(deviceId==null||Router.Broadcast is WasapiSink { IsFailed:false }))return;
        var next=deviceId==null?null:new WasapiSink(deviceId,1,message=>RouteFailed?.Invoke("Virtual microphone: "+message));
        var old=Router.SetBroadcast(next);old?.Dispose();
    }
    private void Deliver(float[] samples,bool alreadyProcessed=false)
    { long began=Stopwatch.GetTimestamp();Router.Deliver(samples,alreadyProcessed);lastConverted=Stopwatch.GetTimestamp();lock(metricsLock)Track(deliveryTimings,Stopwatch.GetElapsedTime(began).TotalMilliseconds); }
    private void Fail(string message)
    {
        if(Interlocked.Exchange(ref failureRaised,1)!=0)return;LastError=message;Router.Fail();if(!stopping)Failed?.Invoke(message);
    }
    public void SetRecording(string? path) { if(path==null)Router.CloseAll();else Router.BeginRecording(path); }
    public Task FinishRecordingAsync(bool comparison=false)=>Router.FinishRecording(comparison).WaitAsync(TimeSpan.FromSeconds(10));
    public async Task StopAsync() { await lifecycle.WaitAsync();try { await StopCoreAsync(); }finally { lifecycle.Release(); } }
    private async Task StopCoreAsync()
    {
        stopping=true;
        try
        {
            if(capture!=null)
            {
                var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);capture.RecordingStopped+=(_,_)=>stopped.TrySetResult();
                try { capture.StopRecording();await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2)); }catch(Exception ex) { LastError??=ex.Message; }
                capture.Dispose();capture=null;
                try { flushCapture?.Invoke(); }catch(Exception ex) { Fail(ex.Message); }
            }
            Router.EndAllAtCapture();
            if(worker?.Connected==true&&!Bypass)
            {
                try { await worker.CallAsync("live_stop",new { session_id=SessionId }).WaitAsync(TimeSpan.FromSeconds(35)); }
                catch(Exception ex) { Fail(ex.Message);await worker.DisposeAsync(); }
            }
            polling?.Cancel();if(pump!=null)await pump;
            if(outgoing!=null&&!Bypass)while(outgoing.Available>0)Deliver(outgoing.Read());
            Router.Flush();await Task.Delay((int)Math.Clamp(OutputQueueMs+35,35,2200));
        }
        finally
        {
            polling?.Cancel();if(pump!=null) { try { await pump; }catch(Exception) { } }pump=null;
            if(worker!=null)worker.Event-=WorkerEvent;
            capture?.Dispose();capture=null;Router.CloseAll();Router.SetMonitor(null,false)?.Dispose();Router.SetBroadcast(null)?.Dispose();
            incoming?.Dispose();outgoing?.Dispose();incoming=outgoing=null;polling?.Dispose();polling=null;worker=null;SessionId=null;stopping=false;
            flushCapture=null;
        }
    }
    public object Diagnostics()=>new { session_id=SessionId,captured_samples=Router.CapturedSamples,converted_samples=Router.ConvertedSamples,
        capture_native_rate=InputNativeRate,capture_channels=InputChannels,routing_rate=48000,
        native_capture_frames=captureResampler?.InputFrames??0,resampled_capture_frames=captureResampler?.OutputFrames??0,
        capture_p95_ms=CaptureP95Ms,inference_ms=InferenceMs,inference_p95_ms=InferenceP95Ms,output_dsp_enqueue_p95_ms=DeliveryP95Ms,block_ms=LiveBlockMs,
        alignment_lookahead_budget_ms=ContextMs,latest_model_signal_delay_ms=ModelSignalDelayMs,model_stages=ModelStages,historical_context_ms=2500,input_queue_ms=InputQueueMs,
        headphones_queue_ms=Router.Monitor?.QueueMs??0,broadcast_queue_ms=Router.Broadcast?.QueueMs??0,
        headphones_frames_read=Router.Monitor?.FramesRead??0,broadcast_frames_read=Router.Broadcast?.FramesRead??0,
        headphones_underruns=Router.Monitor?.Underruns??0,broadcast_underruns=Router.Broadcast?.Underruns??0,
        input_clipped_samples=InputClips,invalid_input_samples=Interlocked.Read(ref nativeInvalid)+Router.InvalidInputSamples,
        accuracy_enabled=Router.AccuracyTap!=null,accuracy_skipped_snapshots=Router.AccuracyTap?.Dropped??0,estimated_only=true,measured_end_to_end_ms=(double?)null,error=LastError };
    public async ValueTask DisposeAsync()=>await StopAsync();
    private sealed class CaptureSource(ISampleProvider source,Action clipped,Action invalid):ISampleProvider
    {
        public WaveFormat WaveFormat=>source.WaveFormat;
        public int Read(float[] buffer,int offset,int count)
        {
            int read=source.Read(buffer,offset,count);
            for(int i=offset;i<offset+read;i++)
            {
                if(!float.IsFinite(buffer[i])) { buffer[i]=0;invalid(); }
                if(Math.Abs(buffer[i])>=.9999f)clipped();
            }
            return read;
        }
    }
    private sealed class MonoProvider(ISampleProvider source):ISampleProvider
    {
        public WaveFormat WaveFormat { get; }=WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate,1);
        private float[] scratch=[];
        public int Read(float[] buffer,int offset,int count)
        {
            int channels=source.WaveFormat.Channels;if(scratch.Length<count*channels)scratch=new float[count*channels];
            int frames=source.Read(scratch,0,count*channels)/channels;
            for(int i=0;i<frames;i++) { float value=0;for(int c=0;c<channels;c++)value+=scratch[i*channels+c];buffer[offset+i]=value/channels; }return frames;
        }
    }
}

// Meter the provider consumed by WASAPI, not merely samples queued by inference.
public sealed class WasapiSink : ILiveAudioSink,ISampleProvider
{
    private readonly object sync=new();
    private readonly BufferedWaveProvider buffer=new(WaveFormat.CreateIeeeFloatWaveFormat(48000,1)) { BufferDuration=TimeSpan.FromSeconds(2),ReadFully=true,DiscardOnBufferOverflow=false };
    private readonly ISampleProvider reader;
    private WasapiOut? output;
    private bool disposed,hasAudio,failed,primed;
    private long firstQueued;
    private readonly int startupCushionMs;
    public bool IsFailed=>failed;
    private float gain;
    private long readStamp,framesRead,underruns;
    public volatile float Volume;
    public string DeviceId { get; }
    public WaveFormat WaveFormat=>buffer.WaveFormat;
    public float Peak { get; private set; }
    public long FramesRead=>Interlocked.Read(ref framesRead);
    public long Underruns=>Interlocked.Read(ref underruns);
    public double LastReadAgeMs=>readStamp==0?double.PositiveInfinity:Stopwatch.GetElapsedTime(readStamp).TotalMilliseconds;
    public double QueueMs { get { lock(sync)return buffer.BufferedDuration.TotalMilliseconds; } }
    public WasapiSink(string deviceId,float volume,Action<string> onFailure,int startupCushionMs=40)
    {
        this.startupCushionMs=Math.Clamp(startupCushionMs,0,100);
        DeviceId=deviceId;Volume=volume;reader=buffer.ToSampleProvider();
        try
        {
            using var enumerator=new MMDeviceEnumerator();using var device=enumerator.GetDevice(deviceId);
            var mix=device.AudioClient.MixFormat;ISampleProvider source=this;
            if(mix.SampleRate!=48000)source=new WdlResamplingSampleProvider(source,mix.SampleRate);
            if(mix.Channels!=1) { var multiplex=new MultiplexingSampleProvider(new[]{source},mix.Channels);for(int c=0;c<mix.Channels;c++)multiplex.ConnectInputToOutput(0,c);source=multiplex; }
            output=new WasapiOut(device,AudioClientShareMode.Shared,true,20);output.Init(source.ToWaveProvider());
            output.PlaybackStopped+=(_,e)=> { if(!disposed&&e.Exception!=null) { lock(sync) { failed=true;buffer.ClearBuffer();Peak=0; }onFailure(e.Exception.Message); } };
            output.Play();
        }
        catch { output?.Dispose();throw; }
    }
    public void Write(float[] samples)
    {
        var bytes=new byte[samples.Length*4];Buffer.BlockCopy(samples,0,bytes,0,bytes.Length);
        lock(sync) { if(disposed||failed)return;buffer.AddSamples(bytes,0,bytes.Length);if(!hasAudio)firstQueued=Stopwatch.GetTimestamp();hasAudio=true; }
    }
    public int Read(float[] samples,int offset,int count)
    {
        lock(sync)
        {
            // Reserve 40 ms once at startup/source switching. Even a large first
            // AI block needs jitter headroom when the next inference takes longer.
            if(!primed&&(!hasAudio||Stopwatch.GetElapsedTime(firstQueued).TotalMilliseconds<startupCushionMs))
            { Array.Clear(samples,offset,count);Peak=0;readStamp=Stopwatch.GetTimestamp();return count; }
            primed=true;
            int available=Math.Min(count,buffer.BufferedBytes/4);reader.Read(samples,offset,count);
            if(disposed||failed) { Array.Clear(samples,offset,count);Peak=0;return count; }
            if(hasAudio&&available<count)Interlocked.Increment(ref underruns);
            Peak=0;for(int i=offset;i<offset+count;i++) { gain+=(Volume-gain)*.00208f;samples[i]*=gain;Peak=Math.Max(Peak,Math.Abs(samples[i])); }
            Interlocked.Add(ref framesRead,available);readStamp=Stopwatch.GetTimestamp();return count;
        }
    }
    public void Silence() { lock(sync) { buffer.ClearBuffer();gain=0;Peak=0;hasAudio=false;primed=false;firstQueued=0; } }
    public void Dispose()
    {
        lock(sync) { if(disposed)return;disposed=true;buffer.ClearBuffer();Peak=0; }
        output?.Stop();output?.Dispose();output=null;
    }
}

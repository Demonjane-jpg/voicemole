using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Voicemole.App;
using Voicemole.Core;

string root=Directory.GetCurrentDirectory(),folder=Path.Combine(root,"artifacts/audio-tests");Directory.CreateDirectory(folder);
if(args.Length>=4&&args[0]=="--render-capture")
{
    var settings=JsonSerializer.Deserialize<AudioSettings>(File.ReadAllText(args[3]),JsonData.Options)!;
    using var reader=new AudioFileReader(args[1]);ISampleProvider input=reader;
    if(input.WaveFormat.Channels==2)input=new StereoToMonoSampleProvider(input);
    if(input.WaveFormat.Channels!=1)throw new InvalidOperationException("Diagnostic capture accepts mono/stereo source recordings.");
    var resampler=new StreamingCaptureResampler(reader.WaveFormat.SampleRate);
    using var writer=new WaveFileWriter(args[2],WaveFormat.CreateIeeeFloatWaveFormat(48000,1));
    float gainState=1,gain=(float)Math.Pow(10,settings.InputGainDb/20);
    void Write(float[] samples)
    { for(int i=0;i<samples.Length;i++) { gainState+=(gain-gainState)*.001388f;samples[i]*=gainState; }writer.WriteSamples(samples,0,samples.Length); }
    var buffer=new float[997];int count;while((count=input.Read(buffer,0,buffer.Length))>0)Write(resampler.Push(buffer.AsSpan(0,count).ToArray()));
    Write(resampler.Flush());return;
}
if(args.Length>=4&&args[0]=="--render-routing")
{
    var settings=JsonSerializer.Deserialize<AudioSettings>(File.ReadAllText(args[3]),JsonData.Options)!;
    using var reader=new AudioFileReader(args[1]);if(reader.WaveFormat.SampleRate!=48000||reader.WaveFormat.Channels!=1)throw new InvalidOperationException("Routing input must be 48 kHz mono.");
    using var router=new LiveAudioRouter();router.Reset(settings);var monitor=new MemorySink("diagnostic-headphones");var broadcast=new MemorySink("diagnostic-virtual");router.SetMonitor(monitor,false);router.SetBroadcast(broadcast);
    var buffer=new float[997];int count;while((count=reader.Read(buffer,0,buffer.Length))>0)router.Deliver(buffer.AsSpan(0,count).ToArray());router.Deliver(router.Processor.Flush(),true);
    foreach(var (label,sink) in new[]{("headphones",monitor),("virtual",broadcast)})
    { using var writer=new WaveFileWriter(args[2]+"-"+label+".wav",WaveFormat.CreateIeeeFloatWaveFormat(48000,1));var samples=sink.Samples.ToArray();writer.WriteSamples(samples,0,samples.Length); }
    JsonData.Save(args[2]+"-routing.json",new { software_only=true,hardware_verified=false,router.ConvertedSamples,headphone_frames=monitor.Samples.Count,virtual_frames=broadcast.Samples.Count,identical=monitor.Samples.SequenceEqual(broadcast.Samples),limiter_lookahead_frames=router.Processor.LatencySamples });return;
}
if(args.Length>=4&&args[0]=="--render-dsp")
{
    var settings=JsonSerializer.Deserialize<AudioSettings>(File.ReadAllText(args[3]),JsonData.Options)!;
    using var reader=new AudioFileReader(args[1]);
    if(reader.WaveFormat.SampleRate!=48000||reader.WaveFormat.Channels!=1)throw new InvalidOperationException("DSP stage input must be 48 kHz mono.");
    var processor=new AudioProcessor { Settings=settings };using var writer=new WaveFileWriter(args[2],WaveFormat.CreateIeeeFloatWaveFormat(48000,1));
    var buffer=new float[997];int count;while((count=reader.Read(buffer,0,buffer.Length))>0) { processor.Process(buffer.AsSpan(0,count));writer.WriteSamples(buffer,0,count); }
    var tail=processor.Flush();writer.WriteSamples(tail,0,tail.Length);return;
}
var checks=new Dictionary<string,bool>();
void Check(bool value,string name) { checks[name]=value;Console.WriteLine((value?"PASS ":"FAIL ")+name);if(!value)throw new Exception(name); }
{
    var contentionTap=new LiveAccuracyTap();var gate=typeof(LiveAccuracyTap).GetField("sync",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(contentionTap)!;
    using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
    var holder=Task.Run(()=> { lock(gate) { entered.Set();release.Wait(); } });entered.Wait();
    var timer=Stopwatch.StartNew();try { contentionTap.Capture(new float[480]);contentionTap.Output(new float[480],0,0);Check(timer.ElapsedMilliseconds<100&&contentionTap.Dropped>=2,"live analysis drops on contention without blocking audio callbacks"); }
    finally { release.Set();await holder;contentionTap.Stop(); }
}
var transport=PlaybackTransport.Toggle(PlaybackStatus.Stopped,null,"one.wav",out bool restart);
Check(transport==PlaybackStatus.Playing&&restart,"Playback starts at the beginning when stopped");
transport=PlaybackTransport.Toggle(transport,"one.wav","one.wav",out restart);
Check(transport==PlaybackStatus.Paused&&!restart,"Play toggles to pause without moving the playback position");
transport=PlaybackTransport.Toggle(transport,"one.wav","ONE.WAV",out restart);
Check(transport==PlaybackStatus.Playing&&!restart,"Play resumes the same track case-insensitively");
transport=PlaybackTransport.Toggle(transport,"one.wav","two.wav",out restart);
Check(transport==PlaybackStatus.Playing&&restart,"Selecting another track starts it at the beginning");
Check(PlaybackTransport.End()==PlaybackStatus.Stopped&&PlaybackTransport.Toggle(PlaybackTransport.End(),"two.wav","two.wav",out restart)==PlaybackStatus.Playing&&restart,"End of file resets transport so replay starts from zero");
Check(PlaybackTransport.Stop()==PlaybackStatus.Stopped,"Stop resets transport state");
var cableRender=new AudioDevice("render-a","CABLE-A Input (VB-Audio Cable A)",IsVirtual:true);
var cableCapture=new AudioDevice("capture-a","CABLE-A Output (VB-Audio Cable A)",IsVirtual:true);
var otherCable=new AudioDevice("capture-b","CABLE-B Output (VB-Audio Cable B)",IsVirtual:true);
Check(VirtualCableRoutes.RecordingFor(cableRender,new[]{otherCable,cableCapture})?.Id=="capture-a","virtual routing maps the matching cable recording endpoint without crossing cables");
Check(VirtualCableRoutes.RecordingFor(cableRender,new[]{otherCable})==null&&VirtualCableRoutes.RecordingFor(new("headphones","Headphones"),new[]{cableCapture})==null,"missing or physical output endpoints cannot masquerade as a Discord cable route");
var tap=new LiveAccuracyTap();var packet=Enumerable.Range(0,48000).Select(i=>(float)(.01*Math.Sin(i*.03))).ToArray();
for(int i=0;i<12;i++) { tap.Capture(packet);tap.Output(packet,i*48000,0); }
Check(tap.Dropped==3&&tap.Reader.TryRead(out var snapshot)&&snapshot.Source.SequenceEqual(snapshot.Converted)&&snapshot.Source.Length==144000,"live accuracy queue stays bounded and skips feedback without losing audio samples");
tap.Stop();tap.Capture(packet);tap.Output(packet,48000*12,0);
Check(!tap.Reader.TryRead(out _),"disabling live accuracy discards pending memory snapshots and stops collecting");
var soakTap=new LiveAccuracyTap();
for(int seconds=0;seconds<1800;seconds++) { soakTap.Capture(packet);soakTap.Output(packet,seconds*48000L,0); }
Check(soakTap.Dropped==599&&soakTap.Reader.TryRead(out _)&&!soakTap.Reader.TryRead(out _),"simulated 30-minute PCM timeline keeps only one queued accuracy snapshot under sustained backpressure");soakTap.Stop();
using(var monitored=new LiveAudioRouter())using(var plain=new LiveAudioRouter())
{
    monitored.Reset(new());plain.Reset(new());monitored.AccuracyTap=new LiveAccuracyTap();
    var analyzedSink=new MemorySink("with-analysis");var plainSink=new MemorySink("without-analysis");monitored.SetMonitor(analyzedSink,false);plain.SetMonitor(plainSink,false);
    for(int n=0;n<4;n++) { monitored.Capture(packet);plain.Capture(packet);monitored.Deliver((float[])packet.Clone());plain.Deliver((float[])packet.Clone()); }
    Check(analyzedSink.Samples.SequenceEqual(plainSink.Samples)&&monitored.Broadcast==null,"enabling bounded accuracy copying does not alter private monitor samples or open broadcasting");
    monitored.Fail();Check(monitored.Broadcast==null&&analyzedSink.Silences>0,"conversion failure silences monitoring even with accuracy enabled");
}
float[] Read(string file) { using var r=new AudioFileReader(file);ISampleProvider source=r;if(source.WaveFormat.Channels==2)source=new StereoToMonoSampleProvider(source);if(source.WaveFormat.SampleRate!=48000)source=new WdlResamplingSampleProvider(source,48000);var data=new List<float>();var chunk=new float[8192];int n;while((n=source.Read(chunk,0,chunk.Length))>0)data.AddRange(chunk.Take(n));return data.ToArray(); }
(long Samples,bool Finite,float Peak) Inspect(string file)
{ using var r=new AudioFileReader(file);var b=new float[8192];long total=0;bool finite=true;float peak=0;int count;while((count=r.Read(b,0,b.Length))>0) { total+=count;for(int i=0;i<count;i++) { finite&=float.IsFinite(b[i]);peak=Math.Max(peak,Math.Abs(b[i])); } }return(total,finite,peak); }
var speech=Enumerable.Range(0,48000).Select(i=>(float)(.04*Math.Sin(i*.031)+.003*Math.Sin(i*.3))).ToArray();speech[^1]=.012f;
foreach(int rate in new[]{16000,44100,48000,96000})
{
    var native=Enumerable.Range(0,rate+137).Select(i=>(float)(.04*Math.Sin(i*.029)+.002*Math.Sin(i*.61))).ToArray();
    Array.Fill(native,.012f,native.Length-64,64);
    var whole=new StreamingCaptureResampler(rate);var expected=whole.Push((float[])native.Clone()).Concat(whole.Flush()).ToArray();
    var streamed=new StreamingCaptureResampler(rate);var actual=new List<float>();
    for(int i=0;i<native.Length;i+=137)actual.AddRange(streamed.Push(native.AsSpan(i,Math.Min(137,native.Length-i)).ToArray()));
    actual.AddRange(streamed.Flush());
    Check(actual.Count==expected.Length&&actual.Zip(expected).All(p=>Math.Abs(p.First-p.Second)<1e-5),$"{rate} Hz microphone resampling is invariant to live packet boundaries");
    Check(Math.Abs(actual.Count-(long)Math.Round(native.Length*48000d/rate))<=1&&actual.TakeLast(32).Any(x=>Math.Abs(x)>.001),$"{rate} Hz resampling retains duration and quiet final tail");
    Check(streamed.Flush().Length==0,$"{rate} Hz capture flush is idempotent");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());var monitor=new MemorySink("headphones");router.SetMonitor(monitor,false);
    router.Capture(speech);router.Deliver((float[])speech.Clone());
    Check(router.Broadcast==null&&monitor.Samples.Count==speech.Length,"private monitoring delivers samples with no broadcast sink");
    var broadcast=new MemorySink("virtual");router.SetBroadcast(broadcast);router.SetMonitor(null,false);
    router.Deliver((float[])speech.Clone());Check(broadcast.Samples.Count==speech.Length,"broadcast works with monitoring disconnected");
    router.SetMonitor(monitor,true);monitor.Samples.Clear();broadcast.Samples.Clear();
    var original=Enumerable.Repeat(.013f,960).ToArray();var converted=Enumerable.Repeat(.19f,960).ToArray();
    router.Capture(original);router.Deliver(converted);
    Check(monitor.Samples.Skip(240).Any(x=>Math.Abs(x-.013f)<1e-6),"original local monitoring receives original samples");
    Check(broadcast.Samples.Skip(240).Any(x=>Math.Abs(x-.19f)<1e-6),"original monitor selection does not replace broadcast with original audio");
    router.Muted=true;router.Capture(original);router.Deliver(converted);
    Check(monitor.Last!.All(x=>x==0)&&broadcast.Last!.All(x=>x==0),"mute silences all live destinations");
    router.Muted=false;router.Fail();int writes=broadcast.Writes;router.Capture(original);router.Deliver(converted);
    Check(broadcast.Writes==writes&&broadcast.Silences>0,"AI failure clears virtual output and prevents further writes including raw audio");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());router.ContextSamples=4800;router.AlignmentUncertaintySamples=960;
    var sink=new MemorySink("virtual");router.SetBroadcast(sink);
    router.Capture(new float[9600]);router.Deliver(new float[9600]);
    router.Muted=true;router.Capture(Enumerable.Repeat(.13f,4800).ToArray());router.Muted=false;router.Capture(new float[4800]);
    router.Deliver(Enumerable.Repeat(.2f,9600).ToArray());
    Check(sink.Last!.Skip(4080).All(x=>x==0),"speech captured while muted remains silenced when delayed conversion finishes after unmute");
    router.Capture(new float[4800]);router.Deliver(Enumerable.Repeat(.2f,4800).ToArray());
    Check(sink.Last!.Skip(240).Any(x=>x>.1f),"broadcast resumes after the muted capture interval and model-alignment uncertainty have passed");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());string path=Path.Combine(folder,"recording.wav");router.BeginRecording(path);
    router.Capture(speech);router.Deliver((float[])speech.Clone());var finished=router.FinishRecording();
    Check(!finished.IsCompleted,"recording waits for pending limiter samples instead of truncating");
    var future=Enumerable.Repeat(.07f,480).ToArray();router.Capture(future);router.Deliver(future);await finished;
    float[] recorded=Read(path);Check(recorded.Length==speech.Length&&Math.Abs(recorded[^1]-speech[^1])<1e-6,"recording contains exact captured interval and final quiet sample");
    var sink=new MemorySink("headphones");router.SetMonitor(sink,false);router.Deliver((float[])speech.Clone());
    Check(sink.Samples.Count==speech.Length&&!router.IsRecording,"stopping recording leaves conversion and monitoring functional");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());router.ContextSamples=4800;
    string a=Path.Combine(folder,"compare-original.wav"),b=Path.Combine(folder,"compare-converted.wav");router.BeginRecording(b,a);
    router.Capture(speech);var delayed=new float[4800].Concat(speech).ToArray();router.Deliver(delayed);var finish=router.FinishRecording(true);router.Flush();await finish;
    Check(Read(a).SequenceEqual(speech)&&Read(b).Length==speech.Length,"paired comparison preserves captured duration and original waveform");
    Check(Math.Abs(Read(b)[^1]-speech[^1])<1e-6,"comparison retains quiet ending after model context and limiter delay");
    Check(!router.IsComparing,"comparison completes without stopping the engine");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());var good=new MemorySink("headphones");var bad=new MemorySink("virtual") { Throw=true };router.SetMonitor(good,false);router.SetBroadcast(bad);
    string? route=null;router.RouteFailed+=(r,_)=>route=r;router.Deliver((float[])speech.Clone());
    Check(route=="virtual microphone"&&router.Broadcast==null&&good.Writes==1,"failed broadcast route is removed while headphones continue");
}
using(var router=new LiveAudioRouter())
{
    router.Reset(new());string a=Path.Combine(folder,"invalid-original.wav"),b=Path.Combine(folder,"invalid-converted.wav");router.BeginRecording(b,a);
    var corrupt=new float[960];corrupt[1]=float.NaN;corrupt[2]=float.PositiveInfinity;router.Capture(corrupt);router.Deliver(corrupt);router.EndAllAtCapture();router.Flush();router.CloseAll();
    Check(router.InvalidInputSamples==2&&Read(a).All(float.IsFinite)&&Read(b).All(float.IsFinite),"invalid capture samples cannot poison original or converted recordings");
}
var legacy=JsonSerializer.Deserialize<AppSettings>("{\"monitoring\":true,\"fast_conversion\":false}",JsonData.Options)!;
Check(legacy.MonitorVolume==.5&&legacy.VoiceSort=="name"&&legacy.ConfirmedHeadphones.Count==0,"legacy settings migrate without enabling broadcasting");

object? gpuReport=null,hardwareReport=null;
if(args.Contains("--gpu")||args.Contains("--soak"))
{
    bool fast=args.Contains("--fast");int seconds=args.Contains("--soak")?1800:8;
    string reference=Path.Combine(root,"artifacts/fixtures/reference.wav");float[] pcm=Read(reference);
    await using var worker=new WorkerClient();worker.Log+=s=> { if(s.Contains("Error")||s.Contains("Traceback"))Console.WriteLine(s); };
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--soak")?36:5));
    await worker.StartAsync(Path.Combine(root,".runtime/seed/Scripts/python.exe"),root,"seed",timeout.Token);
    string session=Guid.NewGuid().ToString("N");using var input=new SharedAudioRing("Local\\audio-qa-in-"+session);using var output=new SharedAudioRing("Local\\audio-qa-out-"+session);
    var inference=new List<double>();string? error=null;JsonElement? flushed=null;
    worker.Event+=(name,data)=> { if(name=="live_error")error=data.ToString();if(name=="live_flushed")flushed=data.Clone();if(name=="live_metrics")lock(inference)inference.Add(data.GetProperty("inference_ms").GetDouble()); };
    var voice=new VoiceProfile { Name="Synthetic QA",References=[reference],Audio=new() { LiveBlockMs=240,LiveDiffusionSteps=4 } };
    var setup=await worker.CallAsync("live_start",new {session_id=session,profile=voice,fast,diffusion_steps=4,block_ms=240,calibrate=true,input_ring=input.Name,output_ring=output.Name},timeout.Token);
    Console.WriteLine("GPU SETUP "+setup);using var router=new LiveAudioRouter();router.Reset(voice.Audio);router.ContextSamples=(int)(setup.GetProperty("context_delay_ms").GetDouble()*48);
    await using var accuracyWorker=new WorkerClient();Task? accuracyJob=null;int analyzedSnapshots=0;LiveAccuracyTap? liveTap=null;
    if(args.Contains("--accuracy"))
    {
        await accuracyWorker.StartAsync(Path.Combine(root,".runtime/seed/Scripts/python.exe"),root,"analysis",timeout.Token);
        await accuracyWorker.CallAsync("analyze_references",new { profile=voice,save_report=false },timeout.Token);
        liveTap=router.AttachAccuracy();
        accuracyJob=Task.Run(async()=>
        {
            await foreach(var snapshot in liveTap.Reader.ReadAllAsync(timeout.Token))
            {
                static string Encode(float[] samples)=>Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
                var feedback=await accuracyWorker.CallAsync("live_accuracy",new { source=Encode(snapshot.Source),converted=Encode(snapshot.Converted) },timeout.Token);
                if(!feedback.GetProperty("feedback_only").GetBoolean()||feedback.GetProperty("audio_saved").GetBoolean())throw new Exception("Live accuracy privacy contract failed");
                Interlocked.Increment(ref analyzedSnapshots);
            }
        });
    }
    var memoryMonitor=new MemorySink("headphones") { RetainSamples=false };router.SetMonitor(memoryMonitor,false);
    WasapiLoopbackCapture? loopback=null;WaveFileWriter? loopbackWriter=null;long loopbackBytes=0;WasapiSink? physical=null;
    if(args.Contains("--hardware"))
    {
        var headphones=AudioService.Devices(DataFlow.Render).FirstOrDefault(d=>d.IsHeadphones&&!d.IsVirtual);
        if(headphones!=null)
        {
            using var enumerator=new MMDeviceEnumerator();using var endpoint=enumerator.GetDevice(headphones.Id);
            loopback=new WasapiLoopbackCapture(endpoint);loopbackWriter=new WaveFileWriter(Path.Combine(folder,"headphones-loopback.wav"),loopback.WaveFormat);
            loopback.DataAvailable+=(_,e)=> { loopbackWriter.Write(e.Buffer,0,e.BytesRecorded);Interlocked.Add(ref loopbackBytes,e.BytesRecorded); };
            loopback.StartRecording();physical=new WasapiSink(headphones.Id,.1f,e=>error=e);router.SetMonitor(physical,false);
        }
    }
    string convertedPath=Path.Combine(folder,fast?"gpu-fast.wav":"gpu-realism.wav");string originalPath=Path.Combine(folder,"gpu-original.wav");router.BeginRecording(convertedPath,originalPath);
    using var pumping=new CancellationTokenSource();var clock=Stopwatch.StartNew();double firstOutput=-1;long delivered=0;
    var pump=Task.Run(async()=> { while(!pumping.IsCancellationRequested) { while(output.Available>0) { var part=output.Read();router.Deliver(part);delivered+=part.Length;if(firstOutput<0)firstOutput=clock.Elapsed.TotalMilliseconds; }await Task.Delay(2); } });
    int total=seconds*48000;long maxQueue=0;
    for(int offset=0;offset<total;offset+=960)
    {
        if(error!=null)throw new Exception(error);var part=new float[960];for(int i=0;i<part.Length;i++)part[i]=pcm[(offset+i)%pcm.Length];
        router.Capture(part);CheckWrite(input.Write(part));maxQueue=Math.Max(maxQueue,input.Available);
        double wait=(offset+960)/48d-clock.Elapsed.TotalMilliseconds;if(wait>0)await Task.Delay((int)wait,timeout.Token);
    }
    router.EndAllAtCapture();await worker.CallAsync("live_stop",new { session_id=session },timeout.Token);pumping.Cancel();await pump;
    while(output.Available>0) { var part=output.Read();router.Deliver(part);delivered+=part.Length; }router.Flush();router.CloseAll();
    Check(error==null&&flushed.HasValue,"real GPU stream stops cleanly and reports a flush");
    Check(firstOutput>=0&&firstOutput<seconds*1000,"converted output arrives during ongoing capture, not after recording ends");
    Check(delivered==total+router.ContextSamples,"real worker flush preserves exact captured timeline and nominal context");
    var inspection=Inspect(convertedPath);
    Check(inspection.Samples==total&&Inspect(originalPath).Samples==total,"real AI paired recording contains both complete intervals");
    Check(inspection.Finite&&inspection.Peak>.001f,"real AI output is finite and contains converted audio");
    if(liveTap!=null)
    {
        liveTap.Stop();await accuracyJob!.WaitAsync(TimeSpan.FromSeconds(15));
        Check(analyzedSnapshots>0&&delivered==total+router.ContextSamples&&error==null,"real bounded CPU accuracy worker round-trips audio snapshots while paced GPU conversion preserves all frames");
    }
    long physicalFrames=physical?.FramesRead??0,underruns=physical?.Underruns??0;
    if(physical!=null)
    {
        await Task.Delay((int)Math.Min(2200,physical.QueueMs+100));router.SetMonitor(null,false)?.Dispose();
        loopback!.StopRecording();await Task.Delay(150);loopback.Dispose();loopbackWriter!.Dispose();
        Check(physicalFrames>0&&loopbackBytes>0&&Inspect(Path.Combine(folder,"headphones-loopback.wav")).Peak>.00001f,"real WASAPI headphone route consumes audio and loopback captures nonzero endpoint audio");
    }
    double[] timings;lock(inference)timings=inference.Order().ToArray();
    double Percent(double q)=>timings.Length==0?0:timings[(int)Math.Min(timings.Length-1,Math.Ceiling(timings.Length*q)-1)];
    gpuReport=new { fast,duration_seconds=seconds,setup,first_output_arrival_ms=firstOutput,inference_p50_ms=Percent(.5),inference_p95_ms=Percent(.95),inference_max_ms=Percent(1),max_input_queue_ms=maxQueue/48d,
        captured_samples=total,delivered_samples=delivered,physical_headphone_frames=physicalFrames,headphone_underruns=underruns,
        accuracy_snapshots=analyzedSnapshots,accuracy_skipped=liveTap?.Dropped??0,
        measured_end_to_end_ms=(double?)null,first_output_is_not_end_to_end_latency=true,listening_verified=false };
    Console.WriteLine("GPU REPORT "+JsonSerializer.Serialize(gpuReport));
    void CheckWrite(bool ok) { if(!ok)throw new Exception("Input overflow during real-time paced capture"); }
}
if(args.Contains("--hardware"))
{
    var mic=AudioService.Devices(DataFlow.Capture).FirstOrDefault(d=>d.IsDefault&&!d.IsVirtual)??AudioService.Devices(DataFlow.Capture).FirstOrDefault(d=>!d.IsVirtual);
    if(mic!=null)
    {
        await using var service=new AudioService { Bypass=true };string? failure=null;service.Failed+=e=>failure=e;
        await service.StartAsync(mic.Id,null,null,null,null,false,4,CancellationToken.None);await Task.Delay(1800);
        Check(service.Router.CapturedSamples>0&&failure==null,"actual physical microphone capture delivers samples with no virtual driver or render route");
        hardwareReport=service.Diagnostics();await service.StopAsync();
    }
}
string reportName=args.Contains("--accuracy")?"accuracy-stream.json":args.Contains("--soak")?"soak.json":args.Contains("--fast")?"fast.json":args.Contains("--gpu")?"realism.json":args.Contains("--hardware")?"microphone.json":"unit.json";
JsonData.Save(Path.Combine(folder,reportName),new {passed=checks.Values.All(x=>x),checks,gpu=gpuReport,hardware=hardwareReport,listening_verified=false});
Console.WriteLine($"{checks.Count} audio behavior checks passed.");

sealed class MemorySink(string id):ILiveAudioSink
{
    public string DeviceId=>id;
    public List<float> Samples { get; }=[];
    public float[]? Last;
    public int Writes,Silences;
    public bool Throw;
    public bool RetainSamples=true;
    private long totalFrames;
    public double QueueMs=>0;
    public float Peak=>Last?.Select(Math.Abs).DefaultIfEmpty().Max()??0;
    public long FramesRead=>totalFrames;
    public long Underruns=>0;
    public double LastReadAgeMs=>0;
    public void Write(float[] data) { if(Throw)throw new IOException("Injected endpoint failure");Last=(float[])data.Clone();if(RetainSamples)Samples.AddRange(data);totalFrames+=data.Length;Writes++; }
    public void Silence() { Last=[];Silences++; }
    public void Dispose() { }
}

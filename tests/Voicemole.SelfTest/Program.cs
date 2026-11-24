using System.Diagnostics;
using System.Text.Json;
using Voicemole.Core;

string root = Directory.GetCurrentDirectory();
int passed = 0;
void Check(bool value, string description)
{
    if (!value) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS: " + description); passed++;
}
var signal = Enumerable.Range(0, 48000).Select(i => (float)(.1 * Math.Sin(i * .051) + .005 * Math.Sin(i * .7))).ToArray();
string recoveryRoot = Path.Combine(root, "artifacts/tests/config-recovery"); Directory.CreateDirectory(recoveryRoot);
string invalidConfig = Path.Combine(recoveryRoot, "voices.json"); File.WriteAllText(invalidConfig, "{interrupted");
var recoveredVoices = JsonData.Read(invalidConfig, () => new List<VoiceProfile>());
Check(recoveredVoices.Count == 0 && Directory.GetFiles(recoveryRoot, "*.invalid-*.json").Length > 0, "invalid library JSON is preserved before config recovery");
signal[^1] = .04f;
var complete = new AudioProcessor(); var full = signal.ToArray(); complete.Process(full);
var flushed = full.Concat(complete.Flush()).ToArray();
Check(flushed.Length == signal.Length + complete.LatencySamples, "limiter flush retains the full timeline");
Check(Math.Abs(flushed[^1] - signal[^1]) < 1e-6, "the last quiet sample survives stop/flush");
Check(flushed.Skip(complete.LatencySamples).Zip(signal).All(pair => Math.Abs(pair.First - pair.Second) < 1e-6), "default controls preserve breaths and quiet signal");
var chunked = new AudioProcessor(); var parts = new List<float>();
for (int i = 0; i < signal.Length; i += 137)
{ var part = signal.AsSpan(i, Math.Min(137, signal.Length - i)).ToArray(); chunked.Process(part); parts.AddRange(part); }
parts.AddRange(chunked.Flush());
Check(parts.SequenceEqual(flushed), "audio is invariant to callback chunk boundaries");
var overload = Enumerable.Range(0, 96000).Select(i => (float)(2.5 * Math.Sin(i * 2.41) + .7 * Math.Sin(i * .057))).ToArray();
overload[900] = float.NaN; overload[1200] = float.PositiveInfinity;
var limiter = new AudioProcessor(); limiter.Process(overload); overload = overload.Concat(limiter.Flush()).ToArray();
Check(overload.All(float.IsFinite), "invalid input cannot poison the audio pipeline");
Check(overload.Max(x => Math.Abs(x)) <= AudioProcessor.Ceiling, "output cannot exceed the limiter sample ceiling");
Directory.CreateDirectory(Path.Combine(root, "artifacts", "tests"));
using (var writer = new BinaryWriter(File.Create(Path.Combine(root, "artifacts", "tests", "limiter.f32")))) foreach (float value in overload) writer.Write(value);
using (var ring = new SharedAudioRing("Local\\voicemole-test-" + Guid.NewGuid().ToString("N")))
{
    for (int n = 0; n < 25; n++)
    {
        var data = Enumerable.Range(n * 13001, 13001).Select(i => (float)i).ToArray();
        Check(ring.Write(data), "ring write " + n);
        var read = ring.Read(data.Length); Check(data.SequenceEqual(read), "ring wrap integrity " + n);
    }
    Check(!ring.Write(new float[SharedAudioRing.Capacity + 1]), "oversized buffers are rejected without overwrite");
}
if (args.Contains("--integration"))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await using var worker = new WorkerClient(); worker.Log += Console.WriteLine;
    await worker.StartAsync(Path.Combine(root, ".runtime/tools/Scripts/python.exe"), root, "tools", timeout.Token);
    var health = await worker.CallAsync("health", new { }, timeout.Token);
    Check(health.GetProperty("ready").GetBoolean(), "actual Python worker handshake through named pipe");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    bool cancellationObserved = false;
    try { await worker.CallAsync("health", new { }, cancelled.Token); } catch (OperationCanceledException) { cancellationObserved = true; }
    Check(cancellationObserved, "already-cancelled requests are rejected before pipe dispatch");
    var decoded = await worker.CallAsync("decode", new { source = Path.Combine(root, "artifacts/fixtures/reference.wav") }, timeout.Token);
    Check(File.Exists(decoded.GetProperty("output").GetString()), "actual FFmpeg decoding and result communication");
    var analysis = await worker.CallAsync("analyze", new { source = decoded.GetProperty("output").GetString() }, timeout.Token);
    Check(analysis.GetProperty("duration_seconds").GetDouble() > 1, "source analysis executes in the tools worker");
    if(args.Contains("--reference-import"))
    {
        var prepared=await worker.CallAsync("prepare_reference",new { source=Path.Combine(root,"artifacts/fixtures/reference.wav"),provenance="Generic synthetic QA speech fixture" },timeout.Token);
        Check(!string.IsNullOrWhiteSpace(prepared.GetProperty("transcript").GetString()),"automatic reference transcription executes through the real worker pipe");
        Check(File.Exists(prepared.GetProperty("reference").GetString())&&File.Exists(prepared.GetProperty("original").GetString()),"automatic reference keeps an excerpt and the original source");
    }
    bool failed = false;
    try { await worker.CallAsync("decode", new { source = Path.Combine(root, "missing-corrupt-file.wav") }, timeout.Token); }
    catch (InvalidOperationException) { failed = true; }
    Check(failed, "corrupt/missing media returns an actionable job failure");
    var recovered = await worker.CallAsync("health", new { }, timeout.Token);
    Check(recovered.GetProperty("ready").GetBoolean(), "worker survives a failed media job");
    using var dead = Process.GetProcessById(worker.ProcessId!.Value); dead.Kill(true);
    await Task.Delay(300);
    bool crashObserved = false;
    try { await worker.CallAsync("health", new { }, timeout.Token); } catch (IOException) { crashObserved = true; }
    Check(crashObserved, "unexpected worker crash stops requests instead of hanging");
    await worker.DisposeAsync(); await worker.DisposeAsync();
    Check(true, "worker cleanup is safe when called more than once");
}
Console.WriteLine($"{passed} checks passed.");
if (args.Contains("--stream-smoke") || args.Contains("--soak"))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(args.Contains("--soak") ? 35 : 4));
    string reference = Path.Combine(root, "artifacts/fixtures/reference.wav");
    string source;
    await using (var media = new WorkerClient())
    {
        await media.StartAsync(Path.Combine(root, ".runtime/tools/Scripts/python.exe"), root, "tools", timeout.Token);
        source = (await media.CallAsync("decode", new { source = reference }, timeout.Token)).GetProperty("output").GetString()!;
    }
    float[] pcm;
    using (var wav = new BinaryReader(File.OpenRead(source)))
    {
        wav.ReadBytes(12); pcm = [];
        while (wav.BaseStream.Position + 8 <= wav.BaseStream.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(wav.ReadBytes(4)); uint length = wav.ReadUInt32();
            if (id == "data") { pcm = new float[length / 4]; for (int i = 0; i < pcm.Length; i++) pcm[i] = wav.ReadSingle(); break; }
            wav.BaseStream.Seek(length + length % 2, SeekOrigin.Current);
        }
    }
    Check(pcm.Length > 48000, "float test fixture decoded for cross-process stream");
    await using var seed = new WorkerClient();
    seed.Log += line => { if (line.Contains("connected") || line.Contains("Traceback") || line.Contains("Error")) Console.WriteLine(line); };
    string? streamError = null;
    var timings = new List<double>();
    seed.Event += (name, data) =>
    {
        if (name == "live_error") streamError = data.GetProperty("error").GetString();
        if (name == "live_metrics") lock (timings) timings.Add(data.GetProperty("inference_ms").GetDouble());
    };
    await seed.StartAsync(Path.Combine(root, ".runtime/seed/Scripts/python.exe"), root, "seed", timeout.Token);
    using var input = new SharedAudioRing("Local\\voicemole-soak-in-" + Guid.NewGuid().ToString("N"));
    using var output = new SharedAudioRing("Local\\voicemole-soak-out-" + Guid.NewGuid().ToString("N"));
    var profile = new VoiceProfile { Name = "Generic test fixture", References = [reference] };
    var started = await seed.CallAsync("live_start", new { profile, input_ring = input.Name, output_ring = output.Name, diffusion_steps = 4 }, timeout.Token);
    Console.WriteLine("Real GPU stream ready: " + started);
    long captured = 0, delivered = 0;
    double largestQueueMs = 0; float largestPeak = 0;
    var dsp = new AudioProcessor();
    int seconds = args.Contains("--soak") ? 1800 : 8;
    var clock = Stopwatch.StartNew(); int lastMinute = 0;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        timeout.Token.ThrowIfCancellationRequested();
        if (streamError != null) throw new Exception(streamError);
        long due = Math.Min((long)(clock.Elapsed.TotalSeconds * 48000), seconds * 48000L);
        while (captured + 960 <= due)
        {
            var block = new float[960]; for (int i = 0; i < block.Length; i++) block[i] = pcm[(captured + i) % pcm.Length];
            CheckWrite(input.Write(block)); captured += block.Length;
        }
        largestQueueMs = Math.Max(largestQueueMs, input.Available / 48.0);
        if (output.Available > 0)
        {
            float[] block = output.Read(); dsp.Process(block); delivered += block.Length;
            if (!block.All(float.IsFinite)) throw new Exception("Non-finite audio in sustained stream.");
            largestPeak = Math.Max(largestPeak, block.Max(Math.Abs));
        }
        int minute = (int)clock.Elapsed.TotalMinutes;
        if (minute > lastMinute) { Console.WriteLine($"Soak {minute}/30 minutes · input queue max {largestQueueMs:F0} ms · captured {captured:N0}"); lastMinute = minute; }
        await Task.Delay(3, timeout.Token);
    }
    var stopped = await seed.CallAsync("live_stop", new { }, timeout.Token);
    while (output.Available > 0) { float[] block = output.Read(); dsp.Process(block); delivered += block.Length; largestPeak = Math.Max(largestPeak, block.Max(Math.Abs)); }
    long context = (long)(started.GetProperty("context_delay_ms").GetDouble() * 48);
    Check(streamError == null, "real conversion completed without worker failure");
    Check(delivered == captured + context, "cross-process stop preserves every captured sample and final model context");
    Check(largestPeak <= AudioProcessor.Ceiling, "sustained output stays below the limiter ceiling");
    double[] values; lock (timings) values = timings.Order().ToArray();
    double p95 = values[(int)((values.Length - 1) * .95)];
    var report = new { duration_seconds = seconds, captured_samples = captured, delivered_samples = delivered,
        max_input_queue_ms = largestQueueMs, inference_p95_ms = p95, max_sample_peak = largestPeak,
        microphone_used = false, virtual_cable_used = false, mode = "realism", diffusion_steps = 4,
        calibrated_block_ms = started.GetProperty("block_ms").GetDouble(), context_ms = started.GetProperty("context_delay_ms").GetDouble() };
    JsonData.Save(Path.Combine(root, "artifacts/tests", args.Contains("--soak") ? "stream-soak.json" : "stream-smoke.json"), report);
    Console.WriteLine(JsonSerializer.Serialize(report, JsonData.Options));
    void CheckWrite(bool success) { if (!success) throw new Exception("Shared audio input overflow."); }
}

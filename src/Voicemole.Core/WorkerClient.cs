using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace Voicemole.Core;

public sealed class WorkerClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = new();
    private readonly SemaphoreSlim writeLock = new(1);
    private NamedPipeServerStream? pipe;
    private StreamWriter? writer;
    private Process? process;
    private Task? readTask, disposeTask;
    private readonly object disposeLock = new();
    private readonly CancellationTokenSource lifetime = new();
    public event Action<string, JsonElement>? Event;
    public event Action<string>? Log;
    public bool Connected => pipe?.IsConnected == true && process?.HasExited == false;
    public int? ProcessId => process?.Id;
    public async Task StartAsync(string python, string root, string engine, CancellationToken ct = default)
    {
        string name = "voicemole-" + Guid.NewGuid().ToString("N");
        pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var info = new ProcessStartInfo(python) { WorkingDirectory = root, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-u", Path.Combine(root, "workers", "worker.py"), "--pipe", name, "--root", root, "--engine", engine })
            info.ArgumentList.Add(arg);
        info.Environment["HF_HOME"] = Path.Combine(root, ".runtime", "hf");
        info.Environment["PYTHONUTF8"] = "1";
        process = Process.Start(info) ?? throw new IOException("Could not start the model worker.");
        process.OutputDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await pipe.WaitForConnectionAsync(timeout.Token); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        readTask = ReadLoop();
        await CallAsync("health", new { }, ct);
    }
    private async Task ReadLoop()
    {
        using var reader = new StreamReader(pipe!, leaveOpen: true);
        Exception failure = new IOException("Model worker disconnected. Output has been muted.");
        try
        {
            while (await reader.ReadLineAsync(lifetime.Token) is string line)
            {
                if (Environment.GetEnvironmentVariable("VOICEMOLE_TRACE") != null) Log?.Invoke("RECEIVED " + line);
                using var doc = JsonDocument.Parse(line); var message = doc.RootElement;
                if (message.TryGetProperty("id", out var id) && pending.TryRemove(id.GetString()!, out var completion))
                {
                    if (message.TryGetProperty("error", out var error)) completion.TrySetException(new InvalidOperationException(error.GetString()));
                    else completion.TrySetResult(message.GetProperty("result").Clone());
                }
                else if (message.TryGetProperty("event", out var evt)) Event?.Invoke(evt.GetString()!, message.GetProperty("data").Clone());
            }
        }
        catch (Exception ex) { failure = ex; }
        foreach (var item in pending) if (pending.TryRemove(item.Key, out var completion)) completion.TrySetException(failure);
        if (!lifetime.IsCancellationRequested) Event?.Invoke("disconnected", JsonSerializer.SerializeToElement(new { error = failure.Message }));
    }
    public async Task<JsonElement> CallAsync(string method, object args, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (writer == null || !Connected) throw new IOException("Worker is not connected.");
        string id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        using var registration = ct.Register(() => { if (pending.TryRemove(id, out var p)) p.TrySetCanceled(ct); _ = CancelRemoteAsync(id); });
        try { await SendAsync(new { id, method, args }); return await completion.Task; }
        finally { pending.TryRemove(id, out _); }
    }
    private async Task SendAsync(object message)
    {
        await writeLock.WaitAsync();
        try
        {
            if (writer == null) throw new IOException("Worker is not connected.");
            await writer.WriteLineAsync(JsonSerializer.Serialize(message, JsonData.Options).Replace("\r", "").Replace("\n", ""));
        }
        finally { writeLock.Release(); }
    }
    private async Task CancelRemoteAsync(string id)
    {
        try { await SendAsync(new { method = "cancel", args = new { id } }); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
    public ValueTask DisposeAsync()
    {
        lock (disposeLock) return new ValueTask(disposeTask ??= DisposeCoreAsync());
    }
    private async Task DisposeCoreAsync()
    {
        lifetime.Cancel();
        if (process != null && !process.HasExited)
        {
            try { await SendAsync(new { method = "shutdown", args = new { } }).WaitAsync(TimeSpan.FromSeconds(2)); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
            catch { if (!process.HasExited) process.Kill(true); }
        }
        if (readTask != null) await readTask;
        writer?.Dispose(); pipe?.Dispose(); process?.Dispose();
        writer = null; pipe = null; process = null; lifetime.Dispose();
    }
}

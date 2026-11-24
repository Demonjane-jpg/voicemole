using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace Voicemole.Core;

// One producer, one consumer. Float32 mono 48kHz. Counters commit after PCM writes.
[SupportedOSPlatform("windows")]
public sealed class SharedAudioRing : IDisposable
{
    public const int Capacity = 192000;
    public const int HeaderBytes = 64;
    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    public string Name { get; }
    public SharedAudioRing(string name)
    {
        Name = name;
        file = MemoryMappedFile.CreateNew(name, HeaderBytes + Capacity * 4L);
        view = file.CreateViewAccessor();
        view.Write(32, 48000); view.Write(36, 1); view.Write(40, Capacity);
    }
    public long Available { get { Thread.MemoryBarrier(); return view.ReadInt64(0) - view.ReadInt64(8); } }
    public bool Write(float[] samples)
    {
        long written = view.ReadInt64(0), read = view.ReadInt64(8);
        if (samples.Length > Capacity - (written - read)) return false;
        int start = (int)(written % Capacity), first = Math.Min(samples.Length, Capacity - start);
        view.WriteArray(HeaderBytes + start * 4L, samples, 0, first);
        if (first < samples.Length) view.WriteArray(HeaderBytes, samples, first, samples.Length - first);
        Thread.MemoryBarrier(); view.Write(0, written + samples.Length); return true;
    }
    public float[] Read(int limit = 8192)
    {
        long written = view.ReadInt64(0), read = view.ReadInt64(8);
        int count = (int)Math.Min(limit, written - read);
        var result = new float[count];
        int start = (int)(read % Capacity), first = Math.Min(count, Capacity - start);
        view.ReadArray(HeaderBytes + start * 4L, result, 0, first);
        if (first < count) view.ReadArray(HeaderBytes, result, first, count - first);
        Thread.MemoryBarrier(); view.Write(8, read + count); return result;
    }
    public void Dispose() { view.Dispose(); file.Dispose(); }
}

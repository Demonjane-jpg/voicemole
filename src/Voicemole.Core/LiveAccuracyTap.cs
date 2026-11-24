using System.Threading.Channels;

namespace Voicemole.Core;

public sealed record AccuracySnapshot(float[] Source,float[] Converted,long Sequence);

// Opt-in, bounded in-memory copy only. No inference, file I/O, waits or user callbacks.
public sealed class LiveAccuracyTap
{
    private readonly object sync=new();
    private readonly float[] history=new float[48000*8];
    private readonly Channel<AccuracySnapshot> snapshots=Channel.CreateBounded<AccuracySnapshot>(new BoundedChannelOptions(1) { FullMode=BoundedChannelFullMode.Wait,SingleReader=true,SingleWriter=true });
    private float[] source=new float[48000*3],converted=new float[48000*3];
    private long captured,sequence,dropped;
    private readonly long startPosition;
    private int used;
    private bool stopped;
    private long invalidBefore,discontinuity,observedDiscontinuity;
    public ChannelReader<AccuracySnapshot> Reader=>snapshots.Reader;
    public long Dropped=>Interlocked.Read(ref dropped);
    public LiveAccuracyTap(long start=0) { captured=start;startPosition=start; }
    public void Capture(ReadOnlySpan<float> samples)
    {
        if(!Monitor.TryEnter(sync))
        {
            Interlocked.Exchange(ref invalidBefore,Interlocked.Add(ref captured,samples.Length));
            Interlocked.Increment(ref discontinuity);Interlocked.Increment(ref dropped);return;
        }
        try
        {
            if(stopped)return;
            foreach(float sample in samples) { history[captured%history.Length]=float.IsFinite(sample)?sample:0;captured++; }
        }
        finally { Monitor.Exit(sync); }
    }
    public void Output(ReadOnlySpan<float> samples,long position,int alignmentDelay)
    {
        if(!Monitor.TryEnter(sync)) { Interlocked.Increment(ref discontinuity);Interlocked.Increment(ref dropped);return; }
        try
        {
            if(stopped)return;
            long generation=Interlocked.Read(ref discontinuity);
            if(generation!=observedDiscontinuity) { used=0;observedDiscontinuity=generation; }
            for(int i=0;i<samples.Length;i++)
            {
                long index=position+i-alignmentDelay;
                if(index<Math.Max(Math.Max(startPosition,captured-history.Length),Interlocked.Read(ref invalidBefore))||index>=captured) { used=0;continue; }
                source[used]=history[index%history.Length];converted[used]=samples[i];used++;
                if(used==source.Length)
                {
                    if(generation!=Interlocked.Read(ref discontinuity)||!snapshots.Writer.TryWrite(new(source,converted,++sequence)))Interlocked.Increment(ref dropped);
                    source=new float[48000*3];converted=new float[source.Length];used=0;
                }
            }
        }
        finally { Monitor.Exit(sync); }
    }
    public void Stop()
    {
        lock(sync) { stopped=true;Array.Clear(history);Array.Clear(source);Array.Clear(converted);snapshots.Writer.TryComplete();while(snapshots.Reader.TryRead(out _)) { } }
    }
}

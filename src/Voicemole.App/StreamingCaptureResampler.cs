using NAudio.Dsp;

namespace Voicemole.App;

// Push complete microphone packets. The output-driven SampleProvider wrapper
// treats short reads as EOF, which must not happen between live callbacks.
public sealed class StreamingCaptureResampler
{
    private readonly int inputRate;
    private readonly WdlResampler? resampler;
    private bool flushed;
    public long InputFrames { get; private set; }
    public long OutputFrames { get; private set; }
    public StreamingCaptureResampler(int inputRate)
    {
        if(inputRate<8000||inputRate>384000)throw new ArgumentOutOfRangeException(nameof(inputRate));
        this.inputRate=inputRate;
        if(inputRate!=48000)
        {
            resampler=new WdlResampler();resampler.SetMode(true,2,false);resampler.SetFilterParms();
            resampler.SetFeedMode(true);resampler.SetRates(inputRate,48000);
        }
    }
    public float[] Push(float[] input)
    {
        if(flushed)throw new InvalidOperationException("Capture resampler already flushed.");
        if(input.Length==0)return [];
        InputFrames+=input.Length;
        if(resampler==null) { OutputFrames+=input.Length;return input; }
        int needed=resampler.ResamplePrepare(input.Length,1,out var buffer,out int offset);
        if(needed!=input.Length)throw new InvalidOperationException("Resampler rejected a complete microphone packet.");
        for(int i=0;i<input.Length;i++)buffer[offset+i]=float.IsFinite(input[i])?input[i]:0;
        var output=new float[(int)Math.Ceiling((input.Length+64)*48000d/inputRate)+128];
        int count=resampler.ResampleOut(output,0,input.Length,output.Length,1);
        OutputFrames+=count;return output.AsSpan(0,count).ToArray();
    }
    public float[] Flush()
    {
        if(flushed)return [];flushed=true;
        if(resampler==null)return [];
        // Deliberately signal EOF once, after capture really stops.
        resampler.ResamplePrepare(1,1,out _,out _);
        var output=new float[1024];int count=resampler.ResampleOut(output,0,0,output.Length,1);
        int remaining=(int)Math.Max(0,Math.Round(InputFrames*48000d/inputRate)-OutputFrames);
        count=Math.Min(count,remaining);OutputFrames+=count;
        return output.AsSpan(0,count).ToArray();
    }
}

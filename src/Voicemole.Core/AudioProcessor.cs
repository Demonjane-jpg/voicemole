namespace Voicemole.Core;

// Stateful across callback boundaries. No amplitude gate, silence trimming, or block normalization.
public sealed class AudioProcessor
{
    public const int SampleRate = 48000;
    public const float Ceiling = 0.891250938f; // -1 dBFS with intersample reconstruction protection.
    private readonly float[] delay = new float[240];
    private readonly float[] history = new float[32];
    private static readonly float[,] Kernels = MakeKernels();
    private int cursor, historyCursor;
    private int limiterHold;
    private float gain = 1, expansion = 1, envelope;
    private float preGain = 1, postGain = 1;
    private int held;
    private bool expansionOpen=true;
    public float InputPeak { get; private set; }
    public float OutputPeak { get; private set; }
    public long ClippedInputSamples { get; private set; }
    public long SamplesProcessed { get; private set; }
    public AudioSettings Settings { get; set; } = new();
    public int LatencySamples => delay.Length;
    public void Process(Span<float> samples, bool applyInputGain = false)
    {
        InputPeak = OutputPeak = 0;
        float pre = applyInputGain ? (float)Math.Pow(10, Settings.InputGainDb / 20) : 1;
        float post = (float)Math.Pow(10, Settings.OutputGainDb / 20);
        float threshold = (float)Math.Pow(10, Settings.ExpanderThresholdDb / 20);
        float release = (float)Math.Exp(-1 / (SampleRate * Math.Max(0.02, Settings.ExpanderReleaseMs / 1000)));
        for (int i = 0; i < samples.Length; i++)
        {
            float x = float.IsFinite(samples[i]) ? samples[i] : 0;
            InputPeak = Math.Max(InputPeak, Math.Abs(x));
            if (Math.Abs(x) >= 0.9999) ClippedInputSamples++;
            preGain += (pre - preGain) * 0.001388f;
            postGain += (post - postGain) * 0.001388f;
            x *= preGain;
            envelope = Math.Max(Math.Abs(x), envelope * 0.9995f);
            float target = 1;
            if (Settings.ExpanderEnabled)
            {
                // 3 dB hysteresis avoids chatter around the opening threshold.
                if (envelope >= threshold) { expansionOpen=true;held=(int)(Settings.ExpanderHoldMs*SampleRate/1000); }
                else if (envelope < threshold*.707946f && expansionOpen)
                { if(held>0)held--;else expansionOpen=false; }
                if(!expansionOpen)target=Math.Max(.15f,envelope/Math.Max(threshold,.00001f));
            }
            expansion = target + (expansion-target)*(target>=expansion?.99584f:release);
            x *= expansion;
            if (Settings.CompressorEnabled && envelope > 0.25f)
                x *= (float)Math.Pow(envelope / 0.25f, -0.5); // 2:1, no automatic makeup gain.
            x *= postGain;
            history[historyCursor] = x;
            historyCursor = (historyCursor + 1) % history.Length;
            float peak = Math.Abs(x);
            // 4x windowed-sinc reconstruction estimates intersample peaks; delayed output allows attack.
            for (int phase = 0; phase < 4; phase++)
            {
                double sum = 0;
                for (int tap = 0; tap < 32; tap++)
                {
                    sum += history[(historyCursor + tap) % 32] * Kernels[phase, tap];
                }
                peak = Math.Max(peak, (float)Math.Abs(sum));
            }
            float wanted = Math.Min(1, Ceiling * 0.98f / Math.Max(peak, 0.000001f));
            if (wanted < gain) { gain = wanted; limiterHold = delay.Length + history.Length; }
            else if (limiterHold > 0) limiterHold--;
            else gain = wanted + (gain - wanted) * 0.9998f;
            float output = Math.Clamp(delay[cursor] * gain, -Ceiling, Ceiling);
            delay[cursor] = x; cursor = (cursor + 1) % delay.Length;
            samples[i] = output;
            OutputPeak = Math.Max(OutputPeak, Math.Abs(output)); SamplesProcessed++;
        }
    }
    public float[] Flush()
    {
        var result = new float[delay.Length]; Process(result); return result;
    }
    private static float[,] MakeKernels()
    {
        var result = new float[4, 32];
        for (int phase = 0; phase < 4; phase++)
        {
            double total = 0;
            for (int tap = 0; tap < 32; tap++)
            {
                double d = tap - 15 - phase / 4.0;
                double value = (Math.Abs(d) < 1e-9 ? 1 : Math.Sin(Math.PI * d) / (Math.PI * d))
                    * (0.5 - 0.5 * Math.Cos(2 * Math.PI * tap / 31));
                result[phase, tap] = (float)value; total += value;
            }
            for (int tap = 0; tap < 32; tap++) result[phase, tap] /= (float)total;
        }
        return result;
    }
}

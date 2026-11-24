"""Natural detail preservation and seamless timeline assembly, independent of speech VAD."""
import numpy as np
from scipy.signal import stft, istft


class StreamingNoiseReducer:
    """Continuous gentle attenuation, without a per-block FFT noise estimate or gate."""
    def __init__(self, strength=0., rate=48000):
        self.strength = float(np.clip(strength, 0, .5))
        self.a = np.exp(-1 / (rate * .02))
        self.power = np.zeros(1)
        self.gain = np.array([self.a])

    def process(self, audio):
        from scipy.signal import lfilter
        audio = np.asarray(audio, dtype=np.float32)
        if not len(audio) or self.strength <= 0: return audio.copy()
        power, self.power = lfilter([1-self.a], [1, -self.a], audio.astype(np.float64)**2, zi=self.power)
        # Never remove quiet material. At the maximum setting the floor is 75%.
        wanted = 1 - .5*self.strength*np.exp(-np.sqrt(np.maximum(power, 0))/.005)
        gain, self.gain = lfilter([1-self.a], [1, -self.a], wanted, zi=self.gain)
        return (audio*gain).astype(np.float32)


class StreamingDetailMixer:
    """Mix missing noise-like detail only; suppress voiced-source double tracking.

    Analysis uses the preceding 40 ms and a smooth gain. The caller must supply
    source audio at the SAME SOLA offset as converted audio.
    """
    def __init__(self, amount=.25, rate=48000):
        self.amount = float(np.clip(amount, 0, 1))
        self.rate = rate
        self.history = np.zeros(rate//25, dtype=np.float32)
        self.weight = 0.
        self.last_weights = np.empty(0, dtype=np.float32)

    def process(self, source, converted):
        source, converted = np.asarray(source, np.float32), np.asarray(converted, np.float32)
        if len(source) != len(converted): raise ValueError("Detail channels must share an aligned timeline.")
        if self.amount<=0:
            self.last_weights=np.zeros(len(source),dtype=np.float32);return converted.copy()
        result = converted.copy()
        weights = np.zeros(len(source), dtype=np.float32)
        step = self.rate//50
        for start in range(0, len(source), step):
            frame = source[start:start+step]
            self.history = np.concatenate((self.history, frame))[-self.rate//25:]
            x = self.history[::3].astype(np.float64)
            x -= x.mean()
            spectrum = np.abs(np.fft.rfft(x*np.hanning(len(x))))
            flatness = np.exp(np.mean(np.log(spectrum+1e-12)))/max(float(spectrum.mean()), 1e-12)
            corr = np.fft.irfft(np.abs(np.fft.rfft(x, n=2048))**2)[:len(x)]
            lo, hi = int(self.rate/3/500), min(len(corr), int(self.rate/3/65))
            periodic = float(np.max(corr[lo:hi])/max(corr[0], 1e-12)) if hi>lo else 1.
            source_power = float(np.mean(frame**2))
            target_power = float(np.mean(converted[start:start+len(frame)]**2))
            missing = np.clip(1-target_power/max(source_power, 1e-12), 0, 1)
            noise_like = np.clip((flatness-.08)/.25, 0, 1)*np.clip((.5-periodic)/.2, 0, 1)
            desired = self.amount*noise_like*missing if source_power>1e-10 else 0.
            # Continuous ramp avoids weight steps at chunk boundaries.
            curve = desired+(self.weight-desired)*np.exp(-np.arange(1,len(frame)+1)/(self.rate*.025))
            self.weight = float(curve[-1]);weights[start:start+len(frame)] = curve
        result = result*(1-weights)+source*weights
        self.last_weights = weights
        return result.astype(np.float32)


def gentle_denoise(audio, strength):
    if strength <= 0 or len(audio) < 1024:
        return audio
    _, _, spectrum = stft(audio, nperseg=1024, noverlap=768)
    magnitude = np.abs(spectrum)
    floor = np.percentile(magnitude, 10, axis=1, keepdims=True)
    mask = np.maximum(1-min(.5,strength), 1-strength*floor/(magnitude+1e-9))
    _, restored = istft(spectrum*mask, nperseg=1024, noverlap=768)
    return restored[:len(audio)].astype(np.float32)


def preserve_details(source, converted, amount, rate=48000):
    size = min(len(source), len(converted))
    return StreamingDetailMixer(amount,rate).process(source[:size],converted[:size])


class TimelineOverlap:
    """Withhold the overlap, then release it on flush; never lose a final utterance tail."""
    def __init__(self, overlap):
        self.overlap = overlap
        self.pending = np.empty(0,dtype=np.float32)

    def push(self, chunk):
        chunk = np.asarray(chunk,dtype=np.float32).copy()
        n = min(len(self.pending),len(chunk),self.overlap)
        if n:
            fade = np.sin(np.linspace(0,np.pi/2,n))**2
            chunk[:n] = self.pending[-n:]*(1-fade)+chunk[:n]*fade
        prefix = self.pending[:-n] if n else self.pending
        hold = min(self.overlap,len(chunk))
        output = np.concatenate([prefix,chunk[:-hold] if hold else chunk])
        self.pending = chunk[-hold:].copy() if hold else np.empty(0,dtype=np.float32)
        return output

    def flush(self):
        result = self.pending
        self.pending = np.empty(0,dtype=np.float32)
        return result

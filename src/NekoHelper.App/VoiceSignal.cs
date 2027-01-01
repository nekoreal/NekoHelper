using System.Runtime.InteropServices;
using NAudio.Dsp;

namespace NekoHelper.App;

// Mono PCM16 at 16 kHz, on the recognizer's private input only.
internal sealed class VoiceSignal
{
    internal const int DefaultBoostDb = 24;
    internal const int MaximumBoostDb = 30;
    private const int Bits = 9;
    private const int Size = 1 << Bits;
    private const int Hop = Size / 2;
    private static readonly float[] Window = Enumerable.Range(0, Size)
        .Select(i => MathF.Sin(MathF.PI * (i + .5f) / Size)).ToArray();
    private readonly Complex[] spectrum = new Complex[Size];
    private readonly float[] frame = new float[Size];
    private readonly float[] tail = new float[Hop];
    private readonly float[] output = new float[Hop];
    private readonly float[] noise = new float[Hop + 1];
    private readonly float[] power = new float[Hop + 1];
    private int index;
    private int warmup;
    private float envelope;
    private float gain = 1;
    private bool enabled;
    private volatile float limit = 1;
    private volatile int peak;

    public int Peak => peak;
    public int BoostDb
    {
        set => limit = MathF.Pow(10, Math.Clamp(value, 0, MaximumBoostDb) / 20f);
    }

    public void Reset()
    {
        Array.Clear(frame);
        Array.Clear(tail);
        Array.Clear(output);
        Array.Clear(noise);
        Array.Clear(power);
        index = warmup = peak = 0;
        envelope = 0;
        gain = 1;
    }

    internal void Process(Span<byte> buffer)
    {
        var samples = MemoryMarshal.Cast<byte, short>(buffer);
        float maxGain = limit;
        if (enabled != (maxGain > 1))
        {
            enabled = maxGain > 1;
            Reset();
        }
        int blockPeak = 0;
        foreach (ref short sample in samples)
        {
            blockPeak = Math.Max(blockPeak, Math.Abs((int)sample));
            if (!enabled)
                continue;
            frame[Hop + index] = sample;
            sample = (short)Math.Clamp(MathF.Round(output[index]), short.MinValue, short.MaxValue);
            if (++index == Hop)
            {
                Filter(maxGain);
                index = 0;
            }
        }
        peak = blockPeak;
    }

    private void Filter(float maxGain)
    {
        // Sine windows with 50% overlap reconstruct the signal with a fixed 32 ms delay.
        for (int i = 0; i < Size; i++)
            spectrum[i] = new Complex { X = frame[i] * Window[i] };
        Array.Copy(frame, Hop, frame, 0, Hop);
        FastFourierTransform.FFT(true, Bits, spectrum);
        if (warmup < 10)
            warmup++;
        for (int i = 0; i <= Hop; i++)
        {
            float energy = spectrum[i].X * spectrum[i].X + spectrum[i].Y * spectrum[i].Y;
            // Follow persistent noise in each band slowly enough to preserve speech.
            float average = power[i] += .35f * (energy - power[i]);
            float rate = average < noise[i] ? .18f : .002f;
            if (warmup < 10)
                rate = 1f / warmup;
            float floor = noise[i] += rate * (average - noise[i]);
            float factor = Math.Clamp(1 - 1.65f * floor / (average + .001f), .12f, 1);
            factor *= i switch { 0 or 1 => 0, 2 => .25f, 3 => .75f, _ => 1 };
            spectrum[i].X *= factor;
            spectrum[i].Y *= factor;
            if (i is > 0 and < Hop)
                spectrum[Size - i] = new Complex { X = spectrum[i].X, Y = -spectrum[i].Y };
        }
        FastFourierTransform.FFT(false, Bits, spectrum);
        float maximum = 0;
        for (int i = 0; i < Hop; i++)
        {
            output[i] = tail[i] + spectrum[i].X * Window[i];
            tail[i] = spectrum[Hop + i].X * Window[Hop + i];
            maximum = Math.Max(maximum, Math.Abs(output[i]));
        }
        // Reduce gain immediately on loud sounds and recover gradually between words.
        envelope = Math.Max(maximum, envelope * .968f);
        float target = Math.Clamp(5400 / Math.Max(1, envelope), 1, maxGain);
        float start = Math.Min(gain, 30000 / Math.Max(1, maximum));
        gain = Math.Min(target, gain + .2f * (target - gain));
        for (int i = 0; i < Hop; i++)
            output[i] *= start + (gain - start) * ((i + 1f) / Hop);
    }
}

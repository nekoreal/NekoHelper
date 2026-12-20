using System.IO;
using NAudio.Wave;

namespace NekoHelper.App;

internal sealed class ActivationChime : IDisposable
{
    private WaveOutEvent? output;
    private RawSourceWaveStream? source;

    public void Play(double volume)
    {
        Dispose();
        if (volume <= 0)
            return;

        const int sampleRate = 24000;
        const int samples = 4200;
        var data = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / sampleRate;
            double envelope = Math.Min(t / 0.012, 1) * Math.Pow(1 - (double)i / samples, 2);
            double note = Math.Sin(2 * Math.PI * 660 * t) + 0.34 * Math.Sin(2 * Math.PI * 990 * t);
            short sample = (short)(note * envelope * Math.Clamp(volume, 0, 1) * 7800);
            data[i * 2] = (byte)sample;
            data[i * 2 + 1] = (byte)(sample >> 8);
        }

        try
        {
            source = new RawSourceWaveStream(new MemoryStream(data, writable: false), new WaveFormat(sampleRate, 16, 1));
            output = new WaveOutEvent { DesiredLatency = 70 };
            output.Init(source);
            output.Play();
        }
        catch (Exception error) when (error is NAudio.MmException or InvalidOperationException)
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        output?.Dispose();
        source?.Dispose();
        output = null;
        source = null;
    }
}

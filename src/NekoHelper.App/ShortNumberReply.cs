using System.Runtime.InteropServices;

namespace NekoHelper.App;

// TinyASR's streaming voice detector can skip one short word such as "пять".
// Keep a bounded clip only while the UI is explicitly asking for a number.
internal sealed class ShortNumberReply(Action<string> onNumber)
{
    private const int Rate = 16000;
    private const int Lead = Rate / 5;
    private const int Pause = Rate * 9 / 10;
    private readonly float[] samples = new float[2 * Rate];
    private int count, active, quiet;
    private bool skip;

    internal void Reset()
    {
        count = active = quiet = 0;
        skip = false;
    }

    // Keep an unfiltered copy so that the second pass can recover a quiet
    // consonant suppressed by the streaming noise filter.
    internal void Capture(ReadOnlySpan<byte> buffer)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(buffer);
        if (count + pcm.Length > samples.Length)
            skip = true;
        if (!skip)
            foreach (short sample in pcm)
                samples[count++] = sample * (1f / 32768);
    }

    internal void Push(TinyAsr decoder, ReadOnlySpan<byte> buffer, string text, bool final)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(buffer);
        // A provisional word may disappear entirely on the next update.
        // Only a committed result should discard the clip immediately.
        if (final && !string.IsNullOrWhiteSpace(text))
            skip = true;
        long energy = 0;
        foreach (short sample in pcm)
            energy += sample * sample;
        if (energy > 150L * 150 * pcm.Length)
        {
            active += pcm.Length;
            quiet = 0;
        }
        else if (active > 0 || skip)
            quiet += pcm.Length;

        if (!skip && active == 0 && count > Lead)
        {
            samples.AsSpan(count - Lead, Lead).CopyTo(samples);
            count = Lead;
        }
        if (quiet < Pause)
            return;

        // Never replace a live transcript or guess from a click or a longer phrase.
        if (!skip && active >= Rate / 8 && string.IsNullOrWhiteSpace(text))
        {
            string reply = CommandText.CleanTranscript(decoder.ReadClip(samples.AsSpan(0, count)));
            if (MusicCommand.ReadVolumeReply(reply) is not null)
                onNumber(reply);
        }
        Reset();
    }
}

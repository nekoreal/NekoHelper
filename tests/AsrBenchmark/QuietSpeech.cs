using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NekoHelper.App;

internal static class QuietSpeech
{
    private static readonly string[] Names = ["никусь", "нико", "ника"];

    internal static void CheckSignal()
    {
        var signal = new VoiceSignal { BoostDb = 0 };
        var buffer = new byte[3200];
        var random = new Random(25);
        random.NextBytes(buffer);
        var original = (byte[])buffer.Clone();
        signal.Process(buffer);
        if (!buffer.AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("Bypass changed the microphone signal");
        signal.BoostDb = VoiceSignal.MaximumBoostDb;
        Array.Clear(buffer);
        for (int i = 0; i < 10; i++)
            signal.Process(buffer);
        if (buffer.Any(b => b != 0))
            throw new InvalidOperationException("Digital silence must stay silent");
        var pcm = MemoryMarshal.Cast<byte, short>(buffer.AsSpan());
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (short)(48 * Math.Sin(i * .15));
        signal.Process(buffer);
        if (signal.Peak > 48 || pcm.ToArray().Max() < 300)
            throw new InvalidOperationException("Quiet input not amplified or input meter measured output");
        Array.Clear(buffer);
        pcm[0] = short.MinValue;
        pcm[1] = short.MaxValue;
        signal.Process(buffer);
        if (signal.Peak != 32768 || pcm[512] >= 0 || pcm[513] <= 0)
            throw new InvalidOperationException("Extreme input wrapped around");
        signal.Reset();
        Array.Clear(buffer);
        signal.Process(buffer);
        if (buffer.Any(b => b != 0))
            throw new InvalidOperationException("Previous audio survived reset");
        var watch = Stopwatch.StartNew();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++)
        {
            original.CopyTo(buffer, 0);
            signal.Process(buffer);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"Quiet speech filter: {watch.Elapsed.TotalMilliseconds / 60:F2} ms/s wall time, {allocated} allocated bytes in 60 s of input");
    }

    internal static async Task Run(string folder, Sample[] samples, bool economy, int boostDb)
    {
        var engine = economy ? VoiceEngine.TinyAsrOnlyLowCpu : VoiceEngine.TinyAsrOnly;
        using var input = await VoiceInput.CreateAsync(TinyAsr.FindModel()!, -1, Names, false, engine);
        input.Signal.BoostDb = boostDb;
        Console.WriteLine($"Automatic boost limit: {boostDb} dB");
        input.CollectCommandTiming = false;
        using var process = Process.GetCurrentProcess();
        bool woke = false;
        var finalText = new List<string>();
        input.Transcript += (text, final, _, _, _) =>
        {
            woke |= CommandText.TryStripConfiguredWake(CommandText.CleanTranscript(text), Names, out _);
            if (final && text.Length != 0)
                finalText.Add(CommandText.CleanTranscript(text).ToLowerInvariant());
        };
        var block = new byte[3200];
        foreach (var (group, level, noise) in new[] {
            ("wake", -58, -78), ("wake", -68, -86), ("command", -58, -78),
            ("wake", -50, -60), ("wake", -22, -85), ("negative", -58, -78), ("background", 0, -58)
        })
        {
            int total = 0, hits = 0, wakes = 0;
            double seconds = 0;
            var start = process.TotalProcessorTime;
            foreach (var sample in samples.Where(x => group switch
            {
                "wake" => x.group == group && Names.Contains(x.@ref.Split(',')[0]),
                "command" => x.group == group && x.@ref is "открой стим" or "включи музыку" or "начни запись" or "загугли погоду на завтра",
                "background" => x.group == "silence",
                _ => x.group == group
            }))
            {
                input.ResetAudio();
                woke = false;
                finalText.Clear();
                byte[] audio = Mix(File.ReadAllBytes(Path.Combine(folder, sample.file)), level, noise, total);
                for (int i = 0; i < audio.Length; i += block.Length)
                {
                    int count = Math.Min(block.Length, audio.Length - i);
                    Buffer.BlockCopy(audio, i, block, 0, count);
                    input.ProcessAudio(block, count);
                }
                total++;
                if (woke) wakes++;
                if ((group == "wake" && !woke) || (group == "negative" && woke))
                    Console.WriteLine($"  {sample.speaker} {sample.@ref} -> {string.Join(" ", finalText)}");
                if (string.Join(" ", finalText) == sample.@ref) hits++;
                seconds += audio.Length / 32000d;
            }
            double cpu = (process.TotalProcessorTime - start).TotalMilliseconds / seconds;
            Console.WriteLine($"{engine} {group} {level}/{noise} dBFS: wake={wakes}/{total}, exact={hits}/{total}, CPU {cpu:F1} ms/s");
        }
    }

    private static byte[] Mix(byte[] audio, int level, int noise, int seed)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(audio.AsSpan());
        double energy = 0;
        foreach (short value in pcm)
            energy += value * (double)value;
        // The synthetic fixtures have 0.2 s of leading and 1.6 s of trailing silence.
        double rms = Math.Sqrt(energy / (pcm.Length - 28800));
        double amplitude = rms == 0 ? 0 : 32768 * Math.Pow(10, level / 20d) / rms;
        double noiseRms = 32768 * Math.Pow(10, noise / 20d);
        var random = new Random(seed);
        for (int i = 0; i < pcm.Length; i++)
        {
            double ambient = (random.NextDouble() - .5) * 3 + .7 * Math.Sin(2 * Math.PI * 100 * i / 16000);
            pcm[i] = (short)Math.Clamp(Math.Round(pcm[i] * amplitude + ambient * noiseRms), -32768, 32767);
        }
        return audio;
    }
}

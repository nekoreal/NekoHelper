using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NekoHelper.App;

internal static class NumberSpeech
{
    private record Sample(string file, string kind, string speaker, string phrase, int expected);

    private static int? Read(string kind, string text)
    {
        text = CommandText.CleanTranscript(text);
        return kind switch
        {
            "volume" => MusicCommand.ReadVolumeReply(text),
            "timer" when ReminderCommand.TryParse(text, out var reminder) && reminder != null =>
                (int)reminder.Delay.TotalSeconds,
            "replay" => InstantReplay.ParseDuration(text),
            _ => null
        };
    }

    internal static async Task Run(string mode)
    {
        if (mode == "numbers-check")
        {
            Check();
            return;
        }
        using var process = Process.GetCurrentProcess();
        process.PriorityClass = ProcessPriorityClass.Idle;
        const string folder = "artifacts/asr-numbers";
        var samples = JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(Path.Combine(folder, "cases.json")))!;
        var engine = mode switch
        {
            "numbers-low" => VoiceEngine.TinyAsrOnlyLowCpu,
            "numbers-vosk" => VoiceEngine.Vosk,
            _ => VoiceEngine.TinyAsrOnly
        };
        bool vosk = engine == VoiceEngine.Vosk;
        using var input = await VoiceInput.CreateAsync((vosk ? VoiceInput.FindModel() : TinyAsr.FindModel())!,
            -1, vosk ? null : ["ника", "нико", "никусь"], false, engine);
        input.Signal.BoostDb = 30;
        var finals = new List<string>();
        string partial = "";
        int elapsed = 0, finished = 0;
        input.Transcript += (text, final, _, _, _) =>
        {
            if (!final)
                partial = text;
            if (final && text.Length != 0)
            {
                finals.Add(text);
                finished = elapsed;
            }
        };
        var block = new byte[3200];
        foreach (var group in samples.GroupBy(s => s.kind))
        {
            int correct = 0, wrong = 0, recovered = 0;
            foreach (var sample in group)
            {
                input.ResetAudio();
                finals.Clear();
                partial = "";
                finished = 0;
                bool reply = sample.kind == "volume" && !sample.phrase.Contains("громкость");
                input.SetNumberReply(reply ? result =>
                {
                    if (finals.Count == 0)
                    {
                        finals.Add(result);
                        recovered++;
                    }
                } : null);
                var data = File.ReadAllBytes(Path.Combine(folder, sample.file));
                int end = data.Length - 64000;
                Array.Resize(ref data, end + 4 * 32000);
                for (int i = 0; i < data.Length; i += block.Length)
                {
                    if (i > end + 32000 && finals.Count > 0) break;
                    int count = Math.Min(block.Length, data.Length - i);
                    elapsed = (i + count - end) / 32;
                    Buffer.BlockCopy(data, i, block, 0, count);
                    input.ProcessAudio(block, count);
                }
                string text = string.Join(" ", finals);
                int? value = Read(group.Key, text);
                if (value == sample.expected)
                {
                    correct++;
                    if (finished > 1600)
                        Console.WriteLine($"Late: {sample.speaker} {sample.phrase}: {finished}ms [{partial}]");
                }
                else
                {
                    if (value != null && text.Length > 0) wrong++;
                    Console.WriteLine($"{sample.speaker}: {sample.phrase} -> [{text}] (partial: {partial}) -> {value}");
                }
            }
            Console.WriteLine($"{engine} {group.Key}: {correct}/{group.Count()} correct, {wrong} incorrect values, {recovered} second passes used");
        }
    }

    private static void Check()
    {
        int checks = 0;
        void Expect(string kind, string text, int? expected)
        {
            int? result = Read(kind, text);
            if (result != expected)
                throw new InvalidOperationException($"{kind}: '{text}' expected {expected}, got {result}");
            checks++;
        }

        for (int i = 0; i <= 100; i++)
            Expect("volume", $"Громкость музыки {i}%.", i);
        foreach (var (phrase, value) in new (string, int)[]
        {
            ("Громкость музыки на двадцать пять процентов", 25), ("до сорока пяти процентов", 45),
            ("двадцать 5", 25), ("две", 2), ("20 пять", 25), ("на 22, пожалуйста", 22),
            ("два пять", 25), ("5 ноль", 50), ("ноль", 0), ("процентов на 30", 30),
            ("сто", 100), ("Ника, установи громкость музыки до пятидесяти", 50), ("в 16", 16),
            ("пятнадцать", 15), ("пятьдесят", 50), ("двадцать одну", 21)
        })
            Expect("volume", phrase, value);
        foreach (string invalid in new[] { "стал", "стоп", "минус пять", "-5", "2,5", "99.5", "двадцать или пять",
                "20 30", "5 10", "сто один", "150%", "громкость музыки потом пауза", "трек 50", "пять минут" })
            Expect("volume", invalid, null);
        Expect("timer", "таймер на две с половиной минуты", 150);
        Expect("timer", "таймер на двадцать одну минуту", 1260);
        Expect("timer", "таймер на одну минуту и 30 секунд", 90);
        Expect("timer", "таймер на 1,5 минуты", 90);
        Expect("timer", "таймер на 1ч 20 мин 30 сек", 4830);
        Expect("timer", "таймер на ноль минут", null);
        Expect("timer", "таймер на сто двадцать пять секунд", 125);
        Expect("replay", "за последние 2 минуты и пять секунд", 125);
        Expect("replay", "последнюю минуту", 60);
        Expect("replay", "полторы минуты", 90);
        Expect("replay", "последние сто двадцать секунд", 120);
        Expect("replay", "1:30", 90);
        Expect("replay", "10 минут", 600);
        Expect("replay", "пятьсот девяносто девять", 599);
        Expect("replay", "601", null);
        Expect("replay", "минуту и потом ещё пять", null);
        Expect("replay", "-5", null);
        Expect("replay", "", 0);
        if (!ReminderCommand.TryParse("напомни через минуту и пять секунд позвонить в 15:30", out var message)
            || message?.Delay.TotalSeconds != 65 || message.Text != "позвонить в 15:30")
            throw new InvalidOperationException("Reminder duration or message changed.");
        if (ClarificationWindow.ParseNumber("выбери второе") != 1 ||
            ClarificationWindow.ParseNumber("вариант номер четыре") != 3 ||
            ClarificationWindow.ParseNumber("одну") != 0 ||
            ClarificationWindow.ParseNumber("номер 11") != -1)
            throw new InvalidOperationException("Incorrect choice index.");
        Console.WriteLine($"{checks + 5} number checks passed.");
    }
}

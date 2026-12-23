using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NekoHelper.App;

internal sealed record QwenVoiceProfile(string Name, string Reference, string Transcript, string Language, string CacheKey)
{
    internal static QwenVoiceProfile Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var profile = document.RootElement;
        string Read(string key) => profile.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 } text ? text : throw new InvalidDataException($"В профиле отсутствует {key}.");

        string filename = Read("reference_audio");
        if (filename != Path.GetFileName(filename) || !Path.GetExtension(filename).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Файл WAV должен лежать рядом с голосовым профилем.");
        string reference = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, filename);
        string transcript = Read("reference_text");
        string language = Read("language");
        using var wav = new NAudio.Wave.WaveFileReader(reference);
        if (wav.TotalTime < TimeSpan.FromSeconds(2) || wav.TotalTime > TimeSpan.FromSeconds(30))
            throw new InvalidDataException("Длительность эталона должна быть от 2 до 30 секунд.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"base-0.6b-v1\n{transcript}\n{language}\n"));
        hash.AppendData(File.ReadAllBytes(reference));
        return new(Read("name"), reference, transcript, language, Convert.ToHexString(hash.GetHashAndReset()));
    }
}

internal static class QwenVoice
{
    private static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper");
    private static readonly string[] Roots = new[] { AppContext.BaseDirectory, Data, LocalProject.Root }
        .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string? Find(params string[] parts) => Roots.Select(root => Path.Combine(root, Path.Combine(parts)))
        .FirstOrDefault(File.Exists);
    internal static string? DefaultProfile => Find("VoiceProfiles", "default.json") ??
        (LocalProject.Root is { } root ? Path.Combine(root, "src", "NekoHelper.App", "VoiceProfiles", "default.json") : null);

    private static string? Python => Find(".tools", "qwen-voice", "Scripts", "python.exe");
    private static string? Renderer => Find("scripts", "render-qwen-voice.py");
    private static string? Model => Find("models", "qwen3-voice-base", "model.safetensors");
    internal static bool Available => Python is not null && Renderer is not null && Model is not null;

    internal static string? PreparedClip(QwenVoiceProfile profile, string text)
    {
        if (text == profile.Transcript)
            return profile.Reference;
        string filename = FileName(profile, text);
        string cached = Path.Combine(Data, "voice-cache", filename);
        return File.Exists(cached) ? cached : Find("VoiceProfiles", "prepared", filename);
    }

    private static string FileName(QwenVoiceProfile profile, string text) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(profile.CacheKey + "\n" + text))) + ".wav";

    internal static async Task PrepareAsync(QwenVoiceProfile profile, IEnumerable<string> texts, CancellationToken token)
    {
        var pending = texts.Distinct(StringComparer.Ordinal).Where(text => text.Length is > 0 and <= 240 &&
            PreparedClip(profile, text) is null).ToArray();
        if (pending.Length == 0)
            return;
        if (Python is not { } python || Renderer is not { } renderer || Model is not { } model)
            throw new FileNotFoundException("Локальная модель Qwen или среда Python не найдена.");

        string folder = Path.Combine(Data, "voice-cache");
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(renderer);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить Qwen.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        try
        {
            var request = new { model = Path.GetDirectoryName(model), reference = profile.Reference,
                transcript = profile.Transcript, language = profile.Language,
                phrases = pending.Select(text => new { text, path = Path.Combine(folder, FileName(profile, text)) }) };
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            await output;
            if (process.ExitCode != 0)
            {
                Debug.WriteLine(await error);
                throw new IOException("Qwen не смог подготовить озвучку.");
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}

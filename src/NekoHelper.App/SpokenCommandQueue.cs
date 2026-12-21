using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static partial class SpokenCommandQueue
{
    internal static string[] Split(string input)
    {
        input = input.Trim();
        var commands = new List<string>();
        int start = 0;
        foreach (Match match in Separators().Matches(input))
        {
            if (!match.Groups["then"].Success)
                continue;
            string part = input[start..match.Index].Trim(' ', ',', ';', '.');
            if (part.Length > 0 && input[(match.Index + match.Length)..].Trim(' ', ',', ';', '.').Length > 0)
            {
                commands.Add(part);
                start = match.Index + match.Length;
            }
        }
        if (commands.Count == 0)
            return [input];
        commands.Add(input[start..].TrimStart(' ', ',', ';', '.'));
        return commands.ToArray();
    }

    internal static bool IsCancellation(string text)
    {
        if (CommandText.TryStripWake(text, out string rest))
            text = rest;
        return AppCommandNames.Normalize(text) is "отмениостальныекоманды" or "отменитьостальныекоманды" or "отмениочередь";
    }

    internal static async Task<string?> RunAsync(IReadOnlyList<string> commands,
        Func<string, Task<string?>> execute, Action<int> showProgress, CancellationToken cancellation)
    {
        for (int index = 0; index < commands.Count; index++)
        {
            if (cancellation.IsCancellationRequested)
                return "Очередь отменена.";
            showProgress(index + 1);
            string? error = await execute(commands[index]);
            if (cancellation.IsCancellationRequested)
                return "Очередь отменена.";
            if (error is not null)
                return $"Команда {index + 1} из {commands.Count}. {error}";
        }
        return null;
    }

    [GeneratedRegex("""«[^»]*(?:»|$)|"[^"]*(?:"|$)|“[^”]*(?:”|$)|(?<![^\s,;.!?])(?<then>(?:(?:а|и)\s+)?потом)(?=$|[\s,;.!?])""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}
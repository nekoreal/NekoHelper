using System.Globalization;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal sealed record ReminderCommand(TimeSpan Delay, string Text)
{
    internal const string Example = "Скажи «Через 25 минут напомни сделать перерыв» или «Таймер на 5 минут».";

    private static readonly Regex ReminderAfterTime = new(
        @"^через\s+(?<duration>.+?)[\s,]+напомни\b[\s,:]*(?<text>.*)$", RegexOptions.IgnoreCase);
    private static readonly Regex DurationPart = new(
        @"\G\s*(?<amount>\d+(?:[.,]\d+)?|\p{L}+(?:\s+\p{L}+){0,2}?)\s+(?<unit>секунда|секунду|секунды|секунд|сек|минута|минуту|минуты|минут|мин|часа|часов|час|ч)\b",
        RegexOptions.IgnoreCase);

    public static bool TryParse(string input, out ReminderCommand? reminder)
    {
        reminder = null;
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        input = input.Trim();
        var afterTime = ReminderAfterTime.Match(input);
        if (afterTime.Success)
        {
            if (TryReadDuration(afterTime.Groups["duration"].Value, out var delay, out string remainder) &&
                remainder.Length == 0 && CleanMessage(afterTime.Groups["text"].Value) is { Length: > 0 } message)
                reminder = new(delay, message);
            return true;
        }

        bool requiresMessage = CommandText.TryPhrase(input, "напомни через", out string tail);
        if (!requiresMessage &&
            !CommandText.TryPhrase(input, "поставь таймер на", out tail) &&
            !CommandText.TryPhrase(input, "установи таймер на", out tail) &&
            !CommandText.TryPhrase(input, "запусти таймер на", out tail) &&
            !CommandText.TryPhrase(input, "таймер на", out tail) &&
            CommandText.PhraseKey(input) != "таймер")
            return false;

        if (TryReadDuration(tail, out var interval, out string text) && (!requiresMessage || text.Length > 0))
            reminder = new(interval, text.Length == 0 ? "Время вышло." : text);
        return true;
    }

    internal static bool TryReadDuration(string input, out TimeSpan delay, out string remainder)
    {
        input = input.Trim();
        double seconds = 0;
        int offset = 0;
        if (CommandText.TryPhrase(input, "полчаса", out remainder))
        {
            delay = TimeSpan.FromMinutes(30);
            remainder = CleanMessage(remainder);
            return true;
        }

        for (var part = DurationPart.Match(input); part.Success; part = part.NextMatch())
        {
            string amount = CommandText.PhraseKey(part.Groups["amount"].Value);
            double? quantity = double.TryParse(part.Groups["amount"].Value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double numeric) ? numeric : amount switch
            {
                "одну" or "одна" => 1,
                "две" => 2,
                "полтора" or "полторы" => 1.5,
                _ => MusicCommand.ReadPercent(amount)
            };
            if (quantity is null)
                break;

            string unit = part.Groups["unit"].Value.ToLowerInvariant();
            seconds += quantity.Value * (unit.StartsWith('ч') ? 3600 : unit.StartsWith('м') ? 60 : 1);
            offset = part.Index + part.Length;
        }
        remainder = CleanMessage(input[offset..]);
        delay = seconds is >= 1 and <= 604800 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        return delay > TimeSpan.Zero;
    }

    private static string CleanMessage(string text) => text.Trim(' ', '\t', '\r', '\n', ',', ':', '.', '«', '»', '"');
}

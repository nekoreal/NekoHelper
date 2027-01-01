using System.Globalization;
using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal sealed record ReminderCommand(TimeSpan Delay, string Text)
{
    internal const string Example = "Скажи «Через 25 минут напомни сделать перерыв» или «Таймер на 5 минут».";

    private static readonly Regex ReminderAfterTime = new(
        @"^через\s+(?<duration>.+?)[\s,]+напомни\b[\s,:]*(?<text>.*)$", RegexOptions.IgnoreCase);
    // Keep the original text after the last complete unit for the reminder itself.
    private static readonly Regex DurationPart = new(
        @"\G(?:\A|(?:\s*,\s*|\s+)(?:и\s+)?)" +
        @"(?:(?<amount>\d+[.,]\d+|(?:\d+|\p{L}+)(?:\s+(?:\d+|\p{L}+)){0,2}?)(?<half>\s+с\s+половиной)?(?:\s+|(?<=\d)))??" +
        @"(?<unit>секунд[ауы]?|сек|минут[ауы]?|мин|часа|часов|час|ч)\b",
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
            string unit = part.Groups["unit"].Value.ToLowerInvariant();
            string amount = part.Groups["amount"].Value.ToLowerInvariant();
            double? quantity = double.TryParse(amount.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double numeric) ? numeric : amount switch
            {
                "" when unit is "час" or "минуту" or "минута" or "секунда" or "секунду" => 1,
                "полтора" or "полторы" => 1.5,
                _ => SpokenNumber.Read(amount)
            };
            if (quantity is null)
                break;
            if (part.Groups["half"].Success)
            {
                if (quantity.Value % 1 != 0)
                    break;
                quantity += 0.5;
            }
            seconds += quantity.Value * (unit.StartsWith('ч') ? 3600 : unit.StartsWith('м') ? 60 : 1);
            offset = part.Index + part.Length;
        }
        remainder = CleanMessage(input[offset..]);
        delay = seconds is >= 1 and <= 604800 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        return delay > TimeSpan.Zero;
    }

    private static string CleanMessage(string text) => text.Trim(' ', '\t', '\r', '\n', ',', ':', '.', '«', '»', '"');
}

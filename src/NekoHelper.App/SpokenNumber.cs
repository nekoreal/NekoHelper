using System.Globalization;

namespace NekoHelper.App;

// Only parse a known numeric argument. Leave titles, searches and messages verbatim.
internal static class SpokenNumber
{
    private static int? Part(string token) => token switch
    {
        "ноль" or "нуль" or "нуля" or "ноля" => 0,
        "один" or "одна" or "одну" or "одно" or "одного" or "одной" => 1,
        "два" or "две" or "двух" => 2,
        "три" or "трех" => 3,
        "четыре" or "четырех" => 4,
        "пять" or "пяти" => 5,
        "шесть" or "шести" => 6,
        "семь" or "семи" => 7,
        "восемь" or "восьми" => 8,
        "девять" or "девяти" => 9,
        "десять" or "десяти" => 10,
        "одиннадцать" or "одиннадцати" => 11,
        "двенадцать" or "двенадцати" => 12,
        "тринадцать" or "тринадцати" => 13,
        "четырнадцать" or "четырнадцати" => 14,
        "пятнадцать" or "пятнадцати" => 15,
        "шестнадцать" or "шестнадцати" => 16,
        "семнадцать" or "семнадцати" => 17,
        "восемнадцать" or "восемнадцати" => 18,
        "девятнадцать" or "девятнадцати" => 19,
        "двадцать" or "двадцати" => 20,
        "тридцать" or "тридцати" => 30,
        "сорок" or "сорока" => 40,
        "пятьдесят" or "пятидесяти" => 50,
        "шестьдесят" or "шестидесяти" => 60,
        "семьдесят" or "семидесяти" => 70,
        "восемьдесят" or "восьмидесяти" => 80,
        "девяносто" or "девяноста" => 90,
        "сто" or "ста" => 100,
        "двести" => 200, "триста" => 300, "четыреста" => 400,
        "пятьсот" => 500, "шестьсот" => 600, "семьсот" => 700,
        "восемьсот" => 800, "девятьсот" => 900,
        _ => int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null
    };

    internal static int? Read(string text, bool allowDigits = false)
    {
        string[] tokens = text.ToLowerInvariant().Replace('ё', 'е')
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is 0 or > 3)
            return null;
        if (tokens.Length == 1)
            return Part(tokens[0]);

        Span<int> parts = stackalloc int[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (Part(tokens[i]) is not { } value)
                return null;
            parts[i] = value;
        }

        // A dictated percentage can arrive as "два пять", "20 пять" or "двадцать 5".
        if (allowDigits && parts[0] < 10)
        {
            int digits = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] > 9 || (char.IsDigit(tokens[i][0]) && tokens[i].Length != 1))
                    return null;
                digits = digits * 10 + parts[i];
            }
            return digits;
        }
        int hundreds = 0;
        if (parts[0] is >= 100 and <= 900 && parts[0] % 100 == 0)
        {
            hundreds = parts[0];
            parts = parts[1..];
        }
        return parts switch
        {
            [> 0 and < 100] => hundreds + parts[0],
            [>= 20 and <= 90, >= 1 and <= 9] when parts[0] % 10 == 0 => hundreds + parts[0] + parts[1],
            _ => null
        };
    }
}

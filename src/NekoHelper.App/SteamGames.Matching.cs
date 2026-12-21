namespace NekoHelper.App;

internal static partial class SteamGames
{


    internal static (InstalledGame? Automatic, InstalledGame[] Suggestions) ResolveInstalled(
        IReadOnlyList<InstalledGame> games, string query, IReadOnlyDictionary<string, string>? aliases = null)
    {
        var ranked = LibraryNameMatch.Rank(games, game => game.Name, query);
        var best = ranked.FirstOrDefault();
        string key = AppCommandNames.Normalize(query);
        var remembered = best is not { Score: >= 100 } && aliases?.TryGetValue(key, out string? id) == true
            ? games.FirstOrDefault(game => game.Id == id) : null;
        var automatic = remembered ?? LibraryNameMatch.Best(ranked, minimumLead: 4);
        return (automatic, ranked.Select(candidate => candidate.Item).ToArray());
    }

    internal static string PreferInstalledTranscript(IReadOnlyList<InstalledGame> games, string primary,
        IEnumerable<string> alternatives, IReadOnlyDictionary<string, string>? aliases)
    {
        if (CommandText.Parse(primary) is not { Kind: CommandKind.StartGame, Argument.Length: > 0 } command ||
            ResolveInstalled(games, command.Argument, aliases).Automatic is not null)
            return primary;

        var digits = command.Argument.Where(char.IsDigit).ToArray();
        string? selectedId = null;
        string selectedText = primary;
        foreach (string alternative in alternatives.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (CommandText.Parse(alternative) is not { Kind: CommandKind.StartGame, Argument.Length: > 0 } candidate ||
                (digits.Length > 0 && !digits.SequenceEqual(candidate.Argument.Where(char.IsDigit))) ||
                ResolveInstalled(games, candidate.Argument, aliases).Automatic is not { } game)
                continue;
            if (selectedId is not null && selectedId != game.Id)
                return primary;
            selectedId = game.Id;
            selectedText = alternative;
        }
        return selectedText;
    }

    internal static InstalledGame[] SearchInstalled(IReadOnlyList<InstalledGame> games, string query) =>
        string.IsNullOrWhiteSpace(query) ? games.ToArray() : LibraryNameMatch.Rank(games, game => game.Name, query).Select(item => item.Item).ToArray();

}

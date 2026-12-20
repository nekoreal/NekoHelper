using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NekoHelper.App;

internal static partial class SteamGames
{
    public static string? FindClient()
    {
        using var steamKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        string? executable = steamKey?.GetValue("SteamExe") as string;
        if (executable is not null && Path.IsPathFullyQualified(executable) && File.Exists(executable))
            return executable;
        if (steamKey?.GetValue("SteamPath") is not string directory || !Path.IsPathFullyQualified(directory))
            return null;
        executable = Path.Combine(directory, "steam.exe");
        return File.Exists(executable) ? executable : null;
    }

    public static bool IsConfiguredToRunAsAdministrator(string executable)
    {
        const string layersPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        string path = Path.GetFullPath(executable);
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var layers = hive.OpenSubKey(layersPath);
            if (layers?.GetValue(path) is string flags &&
                flags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("RUNASADMIN", StringComparer.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static IReadOnlyList<string> FindInstalled(string gameName) =>
        ListInstalled().Where(game => game.Name.Equals(gameName, StringComparison.OrdinalIgnoreCase))
            .Select(game => game.Id).ToArray();

    internal sealed record InstalledGame(string Id, string Name);

    public static IReadOnlyList<InstalledGame> ListInstalled()
    {
        using var steamKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (steamKey?.GetValue("SteamPath") is not string steamPath || !Path.IsPathFullyQualified(steamPath))
            return [];

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
        foreach (var pair in ReadPairs(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf")))
        {
            if (pair.Key.Equals("path", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(pair.Value))
                libraries.Add(pair.Value);
        }

        var matches = new Dictionary<string, InstalledGame>(StringComparer.Ordinal);
        foreach (string library in libraries)
        {
            try
            {
                string steamApps = Path.Combine(library, "steamapps");
                if (!Directory.Exists(steamApps))
                    continue;
                foreach (string manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    string id = Path.GetFileNameWithoutExtension(manifest)["appmanifest_".Length..];
                    string? name = ReadPairs(manifest).FirstOrDefault(pair =>
                        pair.Key.Equals("name", StringComparison.OrdinalIgnoreCase)).Value;
                    if (uint.TryParse(id, out _) && !string.IsNullOrWhiteSpace(name))
                        matches[id] = new(id, name);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A removable or inaccessible library should not block the others.
            }
        }

        return matches.Values.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static List<KeyValuePair<string, string>> ReadPairs(string path)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        try
        {
            foreach (string line in File.ReadLines(path))
            {
                var match = VdfPair().Match(line);
                if (match.Success)
                    pairs.Add(new(match.Groups[1].Value, match.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\"")));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Steam may update manifests while the assistant is reading them.
        }
        return pairs;
    }

    [GeneratedRegex("""^\s*"([^"\\]+)"\s+"((?:\\.|[^"\\])*)"\s*(?://.*)?$""")]
    private static partial Regex VdfPair();
}

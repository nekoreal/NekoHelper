using System.IO;

namespace NekoHelper.App;

internal static class LocalProject
{
    internal static string? Root { get; } = FindRoot();

    private static string? FindRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "NekoHelper.slnx")) &&
                File.Exists(Path.Combine(folder.FullName, "src", "NekoHelper.App", "NekoHelper.App.csproj")))
                return folder.FullName;
        return null;
    }
}

using System.IO;
using System.Text.Json;

namespace NekoHelper.App;

internal sealed record RecordingMarker(TimeSpan Position, string Label)
{
    public string Display => $"{TimeText(Position)} · {Label}";

    internal static string TimeText(TimeSpan time) =>
        $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    internal static string Sidecar(string video) => Path.ChangeExtension(video, ".markers.json");

    internal static void Save(string video, IReadOnlyList<RecordingMarker> markers)
    {
        string path = Sidecar(video);
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(markers));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static RecordingMarker[] Load(string video) =>
        JsonSerializer.Deserialize<RecordingMarker[]>(File.ReadAllText(Sidecar(video)))?
            .Where(marker => marker is not null && marker.Position >= TimeSpan.Zero)
            .OrderBy(marker => marker.Position).ToArray() ?? [];
}

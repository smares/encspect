using System.Text.Json;
using System.Text.Json.Serialization;
using Encspect.Gui.ViewModels;

namespace Encspect.Gui.Views;

// Where a window was, in screen pixels for the position and device-independent units for the size.
// The position is null where it was never known, as in a first session on Wayland, which does not let
// a program place its windows; older settings files hold numbers there.
public sealed record WindowPlacement(int? X, int? Y, double Width, double Height, bool IsMaximized);

// Source-generated, so that reading and writing the settings needs no reflection (NativeAOT has none to give).
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

// Reads the stored columns one by one: an entry that is not a column, as a hand edit can make one, is dropped alone instead of making every setting unreadable.
internal sealed class ColumnSettingsConverter : JsonConverter<List<ColumnSetting>>
{
    public override List<ColumnSetting>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var columns = new List<ColumnSetting>();
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty(nameof(ColumnSetting.Id), out JsonElement id) || id.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!entry.TryGetProperty(nameof(ColumnSetting.Width), out JsonElement width) || width.ValueKind == JsonValueKind.Null)
            {
                columns.Add(new ColumnSetting(id.GetString()!));
            }
            else if (width.ValueKind == JsonValueKind.Number && width.TryGetDouble(out double pixels))
            {
                columns.Add(new ColumnSetting(id.GetString()!, pixels));
            }
        }

        return columns;
    }

    public override void Write(Utf8JsonWriter writer, List<ColumnSetting> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (ColumnSetting column in value)
        {
            writer.WriteStartObject();
            writer.WriteString(nameof(ColumnSetting.Id), column.Id);
            if (column.Width is { } width)
            {
                writer.WriteNumber(nameof(ColumnSetting.Width), width);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}

// The GUI's settings, as JSON in the user's application data folder. Settings that cannot be read
// are ignored, and a failure to write them is not an error worth interrupting anyone for.
public sealed class Settings
{
    private static readonly TimeSpan StaleTemporaryAge = TimeSpan.FromHours(1);

    public WindowPlacement? DetailWindow { get; set; }

    // Whether the detail window's pane of background articles was open, and how wide it was.
    public bool IsTopicPaneOpen { get; set; }

    public double? TopicPaneWidth { get; set; }

    // The share of the detail window's height that the graphs and findings take below the tree and hex view, as the splitter left it.
    public double? GraphPaneShare { get; set; }

    // The file list's columns; absent while the user has changed nothing (ColumnLayout).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(ColumnSettingsConverter))]
    public List<ColumnSetting>? FileListColumns { get; set; }

    // Whether Decode Listed Files has added its columns, which it does once.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AreDecodedColumnsAdded { get; set; }

    [JsonIgnore]
    public string? FilePath { get; private set; }

    // %APPDATA% on Windows, $XDG_CONFIG_HOME or ~/.config on Linux; on macOS .NET maps
    // ApplicationData to ~/Library/Application Support (NSApplicationSupportDirectory).
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Encspect", "settings.json");

    public static Settings Load(string? path)
    {
        Settings? settings = null;
        if (path is not null)
        {
            try
            {
                settings = JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJsonContext.Default.Settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
            }
        }

        settings ??= new Settings();
        settings.FilePath = path;
        return settings;
    }

    public void Save()
    {
        if (FilePath is null)
        {
            return;
        }

        // Written next to the file and moved over it, so two instances closing at once cannot leave
        // a torn file: the last move wins, and each file is whole.
        string temporary = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, SettingsJsonContext.Default.Settings));
            File.Move(temporary, FilePath, overwrite: true);
            SweepStaleTemporaries();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // A temporary file survives only a process that ended between writing and moving it. One an hour
    // old is no other instance's in-flight write.
    private void SweepStaleTemporaries()
    {
        try
        {
            string directory = Path.GetDirectoryName(FilePath)!;
            DateTime cutoff = DateTime.UtcNow - StaleTemporaryAge;
            foreach (string file in Directory.EnumerateFiles(directory, Path.GetFileName(FilePath) + ".*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

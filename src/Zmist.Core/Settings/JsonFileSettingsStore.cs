using System.Text.Json;
using System.Text.Json.Nodes;
using Zmist.Core.Costs;

namespace Zmist.Core.Settings;

/// <summary>
/// Keeps settings as one JSON file (the Mac keeps the same JSON in <c>UserDefaults</c>).
/// Settings saved by an older build lack the newer keys; those take their defaults.
/// A key that is there but malformed still throws.
/// </summary>
public sealed class JsonFileSettingsStore(string path) : ISettingsStore
{
    private readonly Lock _lock = new();

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            if (!File.Exists(path))
            {
                return new AppSettings();
            }
            return Decode(File.ReadAllText(path));
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, Encode(settings));
            File.Move(temporary, path, overwrite: true);
        }
    }

    public static string Encode(AppSettings settings)
    {
        var json = new JsonObject
        {
            ["hotkeyHands"] = settings.HotkeyHands.ToString().ToLowerInvariant(),
            ["dailyLimit"] = new JsonObject { ["nanodollars"] = settings.DailyLimit.Nanodollars },
            ["jsonExportFormat"] = settings.JsonExportFormat.ToString().ToLowerInvariant(),
            ["keepsHistory"] = settings.KeepsHistory,
            ["finishedOnboarding"] = settings.FinishedOnboarding,
            ["screenshotIncludesZmist"] = settings.ScreenshotIncludesZmist,
            ["shareWindowReminderShown"] = settings.ShareWindowReminderShown,
        };
        if (settings.DailyLimitDoubledOn is { } doubled)
        {
            json["dailyLimitDoubledOn"] = doubled.ToUniversalTime().ToString("O");
        }
        if (settings.DailyLimitDeclinedOn is { } declined)
        {
            json["dailyLimitDeclinedOn"] = declined.ToUniversalTime().ToString("O");
        }
        return json.ToJsonString();
    }

    public static AppSettings Decode(string text)
    {
        var json = JsonNode.Parse(text)?.AsObject() ?? throw new JsonException("Settings are not a JSON object.");
        var defaults = new AppSettings();
        return new AppSettings
        {
            HotkeyHands = json["hotkeyHands"] is { } hands ? ParseHands(hands.GetValue<string>()) : defaults.HotkeyHands,
            DailyLimit = json["dailyLimit"] is { } limit ? new Money(limit["nanodollars"]?.GetValue<long>()
                ?? throw new JsonException("dailyLimit has no nanodollars.")) : defaults.DailyLimit,
            JsonExportFormat = json["jsonExportFormat"] is { } format ? ParseFormat(format.GetValue<string>()) : defaults.JsonExportFormat,
            KeepsHistory = json["keepsHistory"]?.GetValue<bool>() ?? defaults.KeepsHistory,
            FinishedOnboarding = json["finishedOnboarding"]?.GetValue<bool>() ?? defaults.FinishedOnboarding,
            DailyLimitDoubledOn = json["dailyLimitDoubledOn"] is { } doubled ? DateTimeOffset.Parse(doubled.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) : null,
            DailyLimitDeclinedOn = json["dailyLimitDeclinedOn"] is { } declined ? DateTimeOffset.Parse(declined.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) : null,
            ScreenshotIncludesZmist = json["screenshotIncludesZmist"]?.GetValue<bool>() ?? defaults.ScreenshotIncludesZmist,
            ShareWindowReminderShown = json["shareWindowReminderShown"]?.GetValue<bool>() ?? defaults.ShareWindowReminderShown,
        };
    }

    private static HotkeyHands ParseHands(string value) => value switch
    {
        "both" => HotkeyHands.Both,
        "right" => HotkeyHands.Right,
        "left" => HotkeyHands.Left,
        _ => throw new JsonException($"Unknown hotkeyHands '{value}'."),
    };

    private static JsonExportFormat ParseFormat(string value) => value switch
    {
        "simple" => JsonExportFormat.Simple,
        "full" => JsonExportFormat.Full,
        _ => throw new JsonException($"Unknown jsonExportFormat '{value}'."),
    };
}

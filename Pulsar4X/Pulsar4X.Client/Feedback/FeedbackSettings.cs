using System;
using System.IO;
using Newtonsoft.Json;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// The feedback client settings, persisted as <see cref="FileName"/> in the client's settings folder (next to
/// game-settings.json). Kept in their own file so they load without the display/SDL settings.
/// </summary>
public sealed class FeedbackSettings
{
    public const string FileName = "feedback-settings.json";

    /// <summary>The tester asked not to be prompted for feedback on exit.</summary>
    public bool ExitPromptDisabled { get; set; }

    /// <summary>Relay URL packages are POSTed to (multipart). Empty (the default): packages stay in the outbox.</summary>
    public string FeedbackEndpoint { get; set; } = "";

    public static FeedbackSettings Load(string directory)
    {
        try
        {
            string path = Path.Combine(directory, FileName);
            if (!File.Exists(path))
                return new FeedbackSettings();
            return JsonConvert.DeserializeObject<FeedbackSettings>(File.ReadAllText(path)) ?? new FeedbackSettings();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to load feedback settings: {ex.Message}");
            return new FeedbackSettings();
        }
    }

    public void Save(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to save feedback settings: {ex.Message}");
        }
    }
}

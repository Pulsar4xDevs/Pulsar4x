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

    /// <summary>The live feedback relay, used when the settings file does not name one.</summary>
    public const string DefaultEndpoint = "https://pulsar4x-feedback-relay.pulsar4x.workers.dev/feedback";

    /// <summary>
    /// The relay URL as stored: null when the file has no <c>FeedbackEndpoint</c> key (or no file), meaning
    /// <see cref="DefaultEndpoint"/>; an explicit empty string turns uploads off (packages stay in the outbox); any
    /// other value overrides the default. Null is not written, so an unset endpoint keeps following the default and
    /// a user's empty string survives a save/load round trip.
    /// </summary>
    [JsonProperty("FeedbackEndpoint", NullValueHandling = NullValueHandling.Ignore)]
    public string? FeedbackEndpoint { get; set; }

    /// <summary>The URL uploads go to: <see cref="FeedbackEndpoint"/>, or the default when unset. Empty = uploads off.</summary>
    [JsonIgnore]
    public string EffectiveEndpoint => FeedbackEndpoint ?? DefaultEndpoint;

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

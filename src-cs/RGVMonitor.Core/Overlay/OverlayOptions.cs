using System.Text.Json;
using System.Text.Json.Serialization;

namespace RGVMonitor.Core.Overlay;

/// Lo que se elige en el configurador. Cada nombre JSON es también el parámetro de la
/// URL que hace lo mismo (&nemrounds=3): si la URL lo lleva, manda la URL.
public sealed record OverlayOptions
{
    public static readonly string[] Widgets =
        { "queue", "pregame", "score", "session", "mvp", "nemesis", "toast", "chat", "music" };

    /// Widgets que no se ven en "todo", separados por comas.
    [JsonPropertyName("hide")] public string Hide { get; init; } = "";
    [JsonPropertyName("scale")] public double Scale { get; init; } = 1;
    [JsonPropertyName("nemrounds")] public int NemRounds { get; init; } = 3;
    [JsonPropertyName("nemevery")] public int NemEvery { get; init; }
    [JsonPropertyName("names")] public string Names { get; init; } = "short";
    [JsonPropertyName("twitch")] public string Twitch { get; init; } = "";
    [JsonPropertyName("chatmax")] public int ChatMax { get; init; } = 5;
    [JsonPropertyName("chatfade")] public int ChatFade { get; init; } = 60;
    [JsonPropertyName("chatbots")] public bool ChatBots { get; init; }
    [JsonPropertyName("goal")] public string Goal { get; init; } = "";
    [JsonPropertyName("pin")] public bool Pin { get; init; }

    /// De dónde se lee la canción (MusicFilter): "auto", "rgtools" u "off".
    [JsonPropertyName("music")] public string Music { get; init; } = MusicFilter.Auto;

    /// Deja cada valor dentro de lo que el overlay sabe pintar.
    public OverlayOptions Normalize()
    {
        var hidden = (Hide ?? "").Split(',', StringSplitOptions.TrimEntries);
        var goal = (Goal ?? "").Trim();
        return this with
        {
            Hide = string.Join(',', Widgets.Where(hidden.Contains)),
            Scale = Math.Round(Math.Clamp(Scale, 0.6, 1.3), 2),
            NemRounds = Math.Clamp(NemRounds, 0, 30),
            NemEvery = Math.Clamp(NemEvery, 0, 30),
            Names = Names is "full" or "off" ? Names : "short",
            Twitch = OverlaySettings.CleanChannel(Twitch),
            Music = Music is MusicFilter.Off or MusicFilter.RgToolsOnly ? Music : MusicFilter.Auto,
            ChatMax = Math.Clamp(ChatMax, 1, 8),
            ChatFade = Math.Clamp(ChatFade, 0, 600),
            Goal = goal.Length > 30 ? goal[..30] : goal,
        };
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    /// null si el texto no es un JSON de opciones válido.
    public static OverlayOptions? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<OverlayOptions>(json)?.Normalize(); }
        catch (JsonException) { return null; }
    }
}

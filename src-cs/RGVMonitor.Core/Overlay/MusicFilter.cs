namespace RGVMonitor.Core.Overlay;

/// La canción que suena. StartedAt = cuándo habría empezado para ir por donde va, así la
/// barra avanza sola sin mandar la posición cada segundo. Duration cero si no se sabe.
public record NowPlaying(string Title, string Artist, DateTimeOffset StartedAt, TimeSpan Duration);

/// Qué sesiones multimedia de Windows pueden salir en el directo.
public static class MusicFilter
{
    public const string Off = "off", RgToolsOnly = "rgtools", Auto = "auto";

    /// RG Tools es un WebView2 y Windows le pone el id genérico de WebView2: solo se da
    /// por suya esa sesión si RG Tools está abierto.
    public static bool IsRgTools(string appId, bool rgToolsRunning) =>
        Has(appId, "musicrg") || (rgToolsRunning && Has(appId, "msedgewebview2"));

    /// Windows dice "Brave", no qué pestaña es. Lo que distingue una canción de un vídeo es
    /// el álbum: Apple Music o Spotify lo mandan y un vídeo de YouTube no.
    public static bool IsAllowed(string mode, string appId, string album, bool rgToolsRunning) => mode switch
    {
        Off => false,
        RgToolsOnly => IsRgTools(appId, rgToolsRunning),
        _ => IsRgTools(appId, rgToolsRunning) || IsAppleMusicApp(appId) || !string.IsNullOrWhiteSpace(album),
    };

    /// La app de Apple Music para Windows no manda álbum: lo pega al artista con una raya.
    public static string ArtistOf(string appId, string artist)
    {
        var dash = IsAppleMusicApp(appId) ? artist.IndexOf(" — ", StringComparison.Ordinal) : -1;
        return (dash > 0 ? artist[..dash] : artist).Trim();
    }

    private static bool IsAppleMusicApp(string appId) => Has(appId, "AppleInc.AppleMusic");

    private static bool Has(string appId, string part) => appId.Contains(part, StringComparison.OrdinalIgnoreCase);
}

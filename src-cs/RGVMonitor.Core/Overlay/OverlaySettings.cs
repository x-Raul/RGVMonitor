namespace RGVMonitor.Core.Overlay;

/// Preferencia "overlays para OBS" en %APPDATA%\RGVMonitor\overlays.txt.
/// Desactivada por defecto: la app base no abre puertos ni hace llamadas extra
/// hasta que el usuario la enciende.
public class OverlaySettings
{
    private readonly string _path;
    private readonly string _twitchPath;
    private readonly string _optionsPath;

    public OverlaySettings(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RGVMonitor", "overlays.txt");
        _twitchPath = Path.Combine(Path.GetDirectoryName(_path)!, "overlays-twitch.txt");
        _optionsPath = Path.Combine(Path.GetDirectoryName(_path)!, "overlays-options.json");
    }

    /// Canal de Twitch para el widget de chat ("" si no hay). Solo letras, números y _.
    public static string CleanChannel(string? text) =>
        new string((text ?? "").Trim().TrimStart('#', '@').ToLowerInvariant()
            .Where(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_').ToArray());

    public string LoadTwitchChannel()
    {
        try { return File.Exists(_twitchPath) ? CleanChannel(File.ReadAllText(_twitchPath)) : ""; }
        catch { return ""; }
    }

    public void SaveTwitchChannel(string channel)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_twitchPath)!);
            File.WriteAllText(_twitchPath, CleanChannel(channel));
        }
        catch { /* no crítico */ }
    }

    /// Opciones del configurador. El canal de Twitch vive en su propio archivo porque
    /// también se edita desde la app.
    public OverlayOptions LoadOptions()
    {
        OverlayOptions? saved = null;
        try { if (File.Exists(_optionsPath)) saved = OverlayOptions.Parse(File.ReadAllText(_optionsPath)); }
        catch { /* ilegible: valores por defecto */ }
        return (saved ?? new OverlayOptions()) with { Twitch = LoadTwitchChannel() };
    }

    /// Lanza si no se puede escribir: el configurador avisa de que no se guardó.
    public void SaveOptions(OverlayOptions options)
    {
        var clean = options.Normalize();
        Directory.CreateDirectory(Path.GetDirectoryName(_optionsPath)!);
        SafeFile.Write(_optionsPath, clean.ToJson());
        File.WriteAllText(_twitchPath, clean.Twitch);
    }

    public bool LoadEnabled()
    {
        try { return File.Exists(_path) && File.ReadAllText(_path).Trim() == "1"; }
        catch { return false; }
    }

    public void SaveEnabled(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, enabled ? "1" : "0");
        }
        catch { /* no crítico: solo se pierde la preferencia */ }
    }
}

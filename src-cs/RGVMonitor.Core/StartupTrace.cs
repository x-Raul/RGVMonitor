using System.Diagnostics;

namespace RGVMonitor.Core;

/// Traza de tiempos del arranque en %APPDATA%\RGVMonitor\startup-trace.log: cada paso
/// y cada petición HTTP con lo que tardó. Se reescribe en cada arranque y solo anota
/// los primeros 2 minutos, así que no crece.
public static class StartupTrace
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object Gate = new();
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RGVMonitor", "startup-trace.log");

    public static void Begin()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.WriteAllText(LogPath, $"Arranque {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        }
        catch { /* la traza nunca debe romper la app */ }
    }

    public static void Mark(string step)
    {
        if (Clock.Elapsed > Window) return;
        var line = $"{Clock.ElapsedMilliseconds,8} ms  [{Environment.CurrentManagedThreadId,3}]  {step}\n";
        lock (Gate)
        {
            try { File.AppendAllText(LogPath, line); } catch { }
        }
    }

    /// Para medir una petición: `var t = StartupTrace.Start();` … `StartupTrace.End(t, "…")`.
    public static long Start() => Clock.ElapsedMilliseconds;

    public static void End(long startedMs, string what)
        => Mark($"{what}  ({Clock.ElapsedMilliseconds - startedMs} ms)");

    /// Quita la parte variable de las URLs (puuids, ids de partida) para leerlas mejor.
    public static string Short(string url)
    {
        var q = url.IndexOf('?');
        var path = q >= 0 ? url[..q] : url;
        var host = path.IndexOf("//", StringComparison.Ordinal);
        if (host >= 0)
        {
            var slash = path.IndexOf('/', host + 2);
            path = slash >= 0 ? path[slash..] : path;
        }
        return System.Text.RegularExpressions.Regex.Replace(
            path, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "{id}");
    }
}

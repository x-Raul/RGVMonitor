using RGVMonitor.Core.Models;

namespace RGVMonitor.Core.Auth;

public static class LogParser
{
    public static string DefaultLogPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VALORANT", "Saved", "Logs", "ShooterGame.log");

    /// Región y versión en una sola lectura, línea a línea y parando en cuanto están las
    /// dos: el log llega a pesar decenas de MB y se lee en cada intento de conexión.
    public static (RegionInfo Region, string Version) ReadSession(string? logPath = null)
    {
        // El juego mantiene el log abierto; hay que abrirlo con FileShare.ReadWrite.
        using var fs = new FileStream(logPath ?? DefaultLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs);
        return ParseSession(reader);
    }

    internal static (RegionInfo Region, string Version) ParseSession(TextReader reader)
    {
        var region = new RegionScan();
        string? version = null;
        while ((version is null || !region.IsComplete) && reader.ReadLine() is { } line)
        {
            version ??= VersionIn(line);
            region.Add(line);
        }
        return (region.Build(), version ?? throw VersionNotFound());
    }

    public static RegionInfo ParseRegion(string logContent)
    {
        var scan = new RegionScan();
        foreach (var line in logContent.Split('\n'))
        {
            scan.Add(line);
            if (scan.IsComplete) break;
        }
        return scan.Build();
    }

    private sealed class RegionScan
    {
        private string? _pd, _glzShard, _glzRegion;

        public bool IsComplete => _pd is not null && _glzShard is not null;

        public void Add(string line)
        {
            if (_pd is null && line.Contains(".a.pvp.net/account-xp/v1/"))
            {
                var before = line.Split(".a.pvp.net/account-xp/v1/")[0];
                _pd = before.Split('.')[^1];
            }
            else if (_glzShard is null && line.Contains("https://glz-"))
            {
                var pieces = line.Split("https://glz-")[1].Split('.');
                if (pieces.Length < 2) return; // línea a medio escribir
                _glzShard = pieces[0];
                _glzRegion = pieces[1];
            }
        }

        public RegionInfo Build()
        {
            if (_pd is null || _glzShard is null || _glzRegion is null)
                throw new InvalidOperationException("No se pudo determinar la región desde el log.");

            return _pd == "pbe"
                ? new RegionInfo("na", "na-1", "na")
                : new RegionInfo(_pd, _glzShard, _glzRegion);
        }
    }

    public static string ParseVersion(string logContent)
    {
        foreach (var line in logContent.Split('\n'))
            if (VersionIn(line) is { } version)
                return version;
        throw VersionNotFound();
    }

    private static string? VersionIn(string line)
    {
        const string marker = "CI server version:";
        var idx = line.IndexOf(marker, StringComparison.Ordinal);
        return idx >= 0 ? line[(idx + marker.Length)..].Trim() : null;
    }

    private static InvalidOperationException VersionNotFound() =>
        new("No se encontró 'CI server version:' en el log.");
}

using System.Diagnostics;
using RGVMonitor.Core.Overlay;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace RGVMonitor.App;

/// Lee la canción que suena de los controles multimedia de Windows (los del panel de
/// volumen) y la manda al overlay. Sin sondeo ni red: solo mira cuando Windows avisa.
public sealed class NowPlayingReader
{
    private const uint MaxCoverBytes = 4 * 1024 * 1024;

    private readonly OverlayHub _hub;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly List<Session> _sessions = new();
    private SessionManager? _manager;
    private volatile string _mode = MusicFilter.Off;
    private int _pending;

    public NowPlayingReader(OverlayHub hub) => _hub = hub;

    /// MusicFilter.Off deja de escuchar y quita la canción del overlay.
    public void SetMode(string mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        Schedule();
    }

    private void OnSessions(SessionManager sender, SessionsChangedEventArgs args) => Schedule();
    private void OnMedia(Session sender, MediaPropertiesChangedEventArgs args) => Schedule();
    private void OnPlayback(Session sender, PlaybackInfoChangedEventArgs args) => Schedule();
    private void OnTimeline(Session sender, TimelinePropertiesChangedEventArgs args) => Schedule();

    /// Al cambiar de canción llegan varios avisos seguidos: se atienden juntos.
    private void Schedule()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            Interlocked.Exchange(ref _pending, 0);
            await _lock.WaitAsync();
            try { await UpdateAsync(); }
            catch { _hub.SetMusic(null, null); /* la app que sonaba se cerró a mitad */ }
            finally { _lock.Release(); }
        });
    }

    private async Task UpdateAsync()
    {
        var mode = _mode;
        Unhook();
        if (mode == MusicFilter.Off)
        {
            if (_manager is not null) _manager.SessionsChanged -= OnSessions;
            _manager = null;
            _hub.SetMusic(null, null);
            return;
        }

        if (_manager is null)
        {
            _manager = await SessionManager.RequestAsync();
            _manager.SessionsChanged += OnSessions;
        }
        foreach (var session in _manager.GetSessions())
        {
            session.MediaPropertiesChanged += OnMedia;
            session.PlaybackInfoChanged += OnPlayback;
            session.TimelinePropertiesChanged += OnTimeline;
            _sessions.Add(session);
        }

        var rgTools = IsRgToolsRunning();
        foreach (var session in _sessions.OrderByDescending(s => MusicFilter.IsRgTools(s.SourceAppUserModelId, rgTools)))
        {
            if (session.GetPlaybackInfo()?.PlaybackStatus !=
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) continue;
            var appId = session.SourceAppUserModelId;
            var media = await session.TryGetMediaPropertiesAsync();
            if (string.IsNullOrWhiteSpace(media?.Title) ||
                !MusicFilter.IsAllowed(mode, appId, media.AlbumTitle, rgTools)) continue;

            var time = session.GetTimelineProperties();
            var artist = string.IsNullOrWhiteSpace(media.Artist) ? media.AlbumArtist : media.Artist;
            _hub.SetMusic(
                new NowPlaying(media.Title.Trim(), MusicFilter.ArtistOf(appId, artist),
                               time.LastUpdatedTime - (time.Position - time.StartTime), time.EndTime - time.StartTime),
                await ReadCoverAsync(media.Thumbnail));
            return;
        }
        _hub.SetMusic(null, null);
    }

    private void Unhook()
    {
        foreach (var session in _sessions)
        {
            session.MediaPropertiesChanged -= OnMedia;
            session.PlaybackInfoChanged -= OnPlayback;
            session.TimelinePropertiesChanged -= OnTimeline;
        }
        _sessions.Clear();
    }

    private static bool IsRgToolsRunning()
    {
        var processes = Process.GetProcessesByName("musicrg");
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    private static async Task<byte[]?> ReadCoverAsync(IRandomAccessStreamReference? cover)
    {
        if (cover is null) return null;
        try
        {
            using var stream = await cover.OpenReadAsync();
            if (stream.Size is 0 or > MaxCoverBytes) return null;
            using var reader = new DataReader(stream);
            var bytes = new byte[await reader.LoadAsync((uint)stream.Size)];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch { return null; }
    }
}

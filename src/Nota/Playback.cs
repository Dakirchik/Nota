using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace Nota
{
    internal enum MediaCommand { Previous, PlayPause, Next, Seek }

    internal sealed class NowPlaying
    {
        internal string Title, Artist;
        internal BitmapSource Cover;
        internal bool Playing, CanPlayPause, CanPrevious, CanNext, CanSeek;
        internal double Position, Duration;
    }

    internal sealed class Playback : IDisposable
    {
        private SessionManager manager;
        private MediaSession session;
        private int mediaChanged = 1;
        private bool disposed;
        private bool refreshing;
        private DateTime retryAt, metadataRetryAt, artworkRetryAt;
        private int artworkMisses;
        private DateTime? incompleteSince;
        private string pendingTitle;
        private NowPlaying track = new NowPlaying();

        internal bool Unavailable { get; private set; }
        internal bool HasCover { get { return track.Cover != null; } }

        internal async Task UpdateAsync()
        {
            if (refreshing || disposed) return;
            refreshing = true;
            try
            {
                if (session == null && track.Title != null) AcceptMetadata(null, null, DateTime.UtcNow);
                if (manager == null)
                {
                    if (DateTime.UtcNow < retryAt) return;
                    manager = await ToTask(SessionManager.RequestAsync());
                    if (disposed) return;
                    Unavailable = false;
                }

                if (DateTime.UtcNow >= retryAt)
                {
                    var active = manager.GetSessions().Where(s => WindowsSource.IsMusicSession(s.SourceAppUserModelId)).ToArray();
                    var preferred = active.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus ==
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        ?? active.FirstOrDefault(s => s == session) ?? active.FirstOrDefault();
                    SelectSession(preferred);
                    retryAt = DateTime.UtcNow.AddSeconds(session == null ? 1 : 2);
                }

                var target = session;
                if (target != null && (Interlocked.Exchange(ref mediaChanged, 0) != 0 ||
                    DateTime.UtcNow >= metadataRetryAt))
                {
                    var media = await ToTask(target.TryGetMediaPropertiesAsync());
                    if (target != session || disposed || Volatile.Read(ref mediaChanged) != 0) return;
                    var title = media == null ? null : media.Title;
                    var artist = media == null ? null : media.Artist;
                    if (String.IsNullOrWhiteSpace(artist) && media != null) artist = media.AlbumArtist;
                    if (!AcceptMetadata(title, artist, DateTime.UtcNow)) return;
                    bool changed = title != track.Title || artist != track.Artist;
                    var cover = changed ? null : track.Cover;
                    if (changed) artworkMisses = 0;
                    if (cover == null && (changed || DateTime.UtcNow >= artworkRetryAt))
                    {
                        var thumbnail = media == null ? null : media.Thumbnail;
                        if (thumbnail != null) cover = await ReadCoverAsync(thumbnail);
                        if (target != session || disposed || Volatile.Read(ref mediaChanged) != 0) return;
                        // Metadata can arrive just before the artwork. Retry quickly
                        // twice, then back off for streams without a thumbnail.
                        if (cover == null)
                            artworkRetryAt = DateTime.UtcNow.AddMilliseconds(++artworkMisses <= 2 ? 200 : 10000);
                    }
                    // Publish one complete snapshot. Draw can run while the image
                    // is decoding and must never see a partially updated track.
                    track = new NowPlaying { Title = title, Artist = artist, Cover = cover };
                    metadataRetryAt = DateTime.UtcNow.AddSeconds(3);
                    if (cover == null && artworkRetryAt < metadataRetryAt) metadataRetryAt = artworkRetryAt;
                }
            }
            catch (Exception ex)
            {
                if (!IsWindowsMediaError(ex)) throw;
                SelectSession(null);
                manager = null;
                Unavailable = true;
                retryAt = DateTime.UtcNow.AddSeconds(4);
            }
            finally { refreshing = false; }
        }

        internal NowPlaying Read()
        {
            if (session == null) return track;
            try
            {
                var playback = session.GetPlaybackInfo();
                var timeline = session.GetTimelineProperties();
                var controls = playback.Controls;
                var playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                double start = timeline.StartTime.TotalSeconds;
                double duration = Math.Max(0, timeline.EndTime.TotalSeconds - start);
                double position = timeline.Position.TotalSeconds - start;
                var now = DateTimeOffset.UtcNow;
                if (playing && timeline.LastUpdatedTime > DateTimeOffset.MinValue && timeline.LastUpdatedTime < now)
                {
                    double rate = playback.PlaybackRate.GetValueOrDefault(1);
                    position += (now - timeline.LastUpdatedTime).TotalSeconds * rate;
                }
                return new NowPlaying
                {
                    Title = track.Title, Artist = track.Artist, Cover = track.Cover,
                    Playing = playing, CanPlayPause = controls.IsPlayPauseToggleEnabled ||
                        (playing ? controls.IsPauseEnabled : controls.IsPlayEnabled),
                    CanPrevious = controls.IsPreviousEnabled, CanNext = controls.IsNextEnabled,
                    CanSeek = controls.IsPlaybackPositionEnabled && duration > 0,
                    Duration = duration, Position = Math.Max(0, duration > 0 ? Math.Min(duration, position) : position)
                };
            }
            catch (Exception ex)
            {
                if (!IsWindowsMediaError(ex)) throw;
                return track;
            }
        }

        internal async Task<bool> SendAsync(MediaCommand command, double seconds)
        {
            var target = session;
            if (target == null) return false;
            try
            {
                switch (command)
                {
                    case MediaCommand.Previous: return await ToTask(target.TrySkipPreviousAsync());
                    case MediaCommand.Next: return await ToTask(target.TrySkipNextAsync());
                    case MediaCommand.PlayPause:
                        var playback = target.GetPlaybackInfo();
                        if (playback.Controls.IsPlayPauseToggleEnabled)
                            return await ToTask(target.TryTogglePlayPauseAsync());
                        return playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                            ? await ToTask(target.TryPauseAsync()) : await ToTask(target.TryPlayAsync());
                    case MediaCommand.Seek:
                        var timeline = target.GetTimelineProperties();
                        var offset = timeline.StartTime + TimeSpan.FromSeconds(seconds);
                        var min = timeline.MaxSeekTime > timeline.MinSeekTime ? timeline.MinSeekTime : timeline.StartTime;
                        var max = timeline.MaxSeekTime > timeline.MinSeekTime ? timeline.MaxSeekTime : timeline.EndTime;
                        long position = Math.Max(min.Ticks, Math.Min(max.Ticks, offset.Ticks));
                        return await ToTask(target.TryChangePlaybackPositionAsync(position));
                    default: return false;
                }
            }
            catch (Exception ex)
            {
                if (!IsWindowsMediaError(ex)) throw;
                return false;
            }
        }

        // A media session can briefly publish an empty or generic title between
        // valid snapshots. Keep the entire last track, including its artwork.
        private bool AcceptMetadata(string title, string artist, DateTime now)
        {
            bool empty = String.IsNullOrWhiteSpace(title);
            bool noArtist = String.IsNullOrWhiteSpace(artist);
            var text = empty ? null : title.Trim();
            bool generic = String.Equals(text, "Название трека", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(text, "Track title", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(text, "Track name", StringComparison.OrdinalIgnoreCase) ||
                (noArtist && (text == "Яндекс Музыка" || text == "Yandex Music"));
            bool lostArtist = noArtist && title == track.Title && !String.IsNullOrWhiteSpace(track.Artist);
            if (empty || generic || lostArtist)
            {
                // A genuine song can have the same name as a placeholder.
                // Accept it if the title and artist persist beyond the grace period.
                string candidate = empty || (generic && noArtist) ? null : text;
                if (!incompleteSince.HasValue || pendingTitle != candidate)
                {
                    incompleteSince = now;
                    pendingTitle = candidate;
                }
                if ((now - incompleteSince.Value).TotalMilliseconds < 1500)
                {
                    metadataRetryAt = now.AddMilliseconds(200);
                    return false;
                }
                if (candidate == null)
                {
                    if (track.Title != null) track = new NowPlaying();
                    metadataRetryAt = now.AddSeconds(1);
                    return false;
                }
            }
            incompleteSince = null;
            pendingTitle = null;
            return true;
        }

        private void SelectSession(MediaSession selected)
        {
            if (session == selected) return;
            if (session != null) SetMediaListener(session, false);
            session = selected;
            // Do not clear the visible title while the replacement session loads.
            if (selected == null && track.Title != null) AcceptMetadata(null, null, DateTime.UtcNow);
            artworkMisses = 0;
            metadataRetryAt = artworkRetryAt = DateTime.MinValue;
            if (session != null) SetMediaListener(session, true);
        }

        private void SetMediaListener(MediaSession target, bool subscribe)
        {
            try
            {
                if (subscribe) target.MediaPropertiesChanged += OnMediaChanged;
                else target.MediaPropertiesChanged -= OnMediaChanged;
            }
            catch (Exception ex) { if (!IsWindowsMediaError(ex)) throw; }
        }

        private void OnMediaChanged(MediaSession sender, MediaPropertiesChangedEventArgs args)
        {
            Interlocked.Exchange(ref mediaChanged, 1);
        }

        private static async Task<BitmapSource> ReadCoverAsync(IRandomAccessStreamReference reference)
        {
            try
            {
                using (var stream = await ToTask(reference.OpenReadAsync()).ConfigureAwait(false))
                {
                    if (stream.Size == 0 || stream.Size > 12 * 1024 * 1024) return null;
                    using (var reader = new DataReader(stream))
                    {
                        var data = new byte[await ToTask(reader.LoadAsync((uint)stream.Size)).ConfigureAwait(false)];
                        reader.ReadBytes(data);
                        using (var buffer = new MemoryStream(data))
                        {
                            var image = new BitmapImage();
                            image.BeginInit();
                            image.DecodePixelWidth = 256;
                            image.CacheOption = BitmapCacheOption.OnLoad;
                            image.StreamSource = buffer;
                            image.EndInit();
                            image.Freeze();
                            return image;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsWindowsMediaError(ex) && !(ex is IOException) &&
                    !(ex is NotSupportedException) && !(ex is FormatException)) throw;
                return null;
            }
        }

        internal static Task<T> ToTask<T>(IAsyncOperation<T> operation)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed = (result, status) =>
            {
                try { completion.TrySetResult(result.GetResults()); }
                catch (Exception ex) { completion.TrySetException(ex); }
            };
            return completion.Task;
        }

        private static bool IsWindowsMediaError(Exception ex)
        {
            return ex is System.Runtime.InteropServices.COMException || ex is UnauthorizedAccessException ||
                ex is InvalidOperationException || ex is OperationCanceledException;
        }

        public void Dispose()
        {
            disposed = true;
            SelectSession(null);
            manager = null;
        }
    }
}

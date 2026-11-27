using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Models.Records;
using SpotifyAPI.Web;

namespace KK.SFPlayer.Services
{
    internal sealed class PlaylistMembershipService(ITrackSearchService search)
    {
        private Dictionary<string, List<PlaylistMatch>> _matches = [];
        private int _generation;

        public event EventHandler? Changed;

        public IReadOnlyList<PlaylistInfo> Playlists { get; private set; } = [];

        public bool IsChecking { get; private set; }

        public bool IsComplete { get; private set; }

        public bool IsReady { get; private set; }

        public IReadOnlyList<PlaylistMatch> Find(string? uri) =>
            uri is not null && _matches.TryGetValue(uri, out var matches) ? matches : [];

        public void Clear()
        {
            _generation++;
            IsChecking = false;
            _matches.Clear();
            Playlists = [];
            IsComplete = false;
            IsReady = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async Task RefreshAsync(CancellationToken cancellationToken)
        {
            var generation = ++_generation;
            IsReady = false;
            IsChecking = true;
            Changed?.Invoke(this, EventArgs.Empty);
            var complete = true;
            try
            {
                var playlists = await search.GetSearchPlaylistsAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var contents = new List<(PlaylistInfo Playlist, IReadOnlyList<TrackInfo> Tracks)>();
                foreach (var playlist in playlists)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var tracks = await search.GetSearchPlaylistTracksAsync(playlist, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        contents.Add((playlist, tracks));
                    }
                    catch (APIException exception) when (exception.Response?.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    {
                        complete = false;
                    }
                }
                var matches = await Task.Run(() => BuildMatches(contents, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _generation)
                {
                    return;
                }
                _matches = matches;
                Playlists = playlists;
                IsComplete = complete;
                IsReady = true;
            }
            finally
            {
                if (generation == _generation)
                {
                    IsChecking = false;
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private static Dictionary<string, List<PlaylistMatch>> BuildMatches(
            IEnumerable<(PlaylistInfo Playlist, IReadOnlyList<TrackInfo> Tracks)> contents,
            CancellationToken cancellationToken)
        {
            var result = new Dictionary<string, List<PlaylistMatch>>();
            foreach (var (playlist, tracks) in contents)
            {
                var seen = new HashSet<string>();
                foreach (var track in tracks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!seen.Add(track.Uri))
                    {
                        continue;
                    }
                    if (!result.TryGetValue(track.Uri, out var matches))
                    {
                        result[track.Uri] = matches = [];
                    }
                    matches.Add(new PlaylistMatch(playlist, track));
                }
            }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using KK.SFPlayer.Models.Records;

namespace KK.SFPlayer.Services
{
    internal sealed class PlaybackQueueContext(string? playlistUri, IEnumerable<string>? trackUris)
    {
        private readonly HashSet<string>? _trackUris = trackUris is null ? null : new HashSet<string>(trackUris);

        public PlaybackProgress Normalize(PlaybackProgress progress)
        {
            if (progress.TrackUri is null)
            {
                return progress with { ContextUri = null };
            }
            var ownsTrack = _trackUris is not null && (_trackUris.Contains(progress.TrackUri) ||
                (progress.OriginalTrackUri is { } original && _trackUris.Contains(original)));
            if (ownsTrack)
            {
                return progress with { ContextUri = playlistUri };
            }
            if (_trackUris is not null || playlistUri is null)
            {
                return progress;
            }
            var hasPlaylistContext = progress.ContextUri?.Contains(":playlist:", StringComparison.Ordinal) == true;
            var samePlaylist = progress.ContextUri is { } context && hasPlaylistContext && context[(context.LastIndexOf(':') + 1)..] ==
                playlistUri[(playlistUri.LastIndexOf(':') + 1)..];
            return !hasPlaylistContext || samePlaylist ? progress with { ContextUri = playlistUri } : progress;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using SpotifyAPI.Web;

namespace KK.SFPlayer.Services
{
    internal sealed partial class MPlayerService
    {
        public async Task<SearchPage> SearchTracksAsync(string query, int offset, CancellationToken cancellationToken)
        {
            var client = await GetClientAsync(cancellationToken);
            var result = await client.Search.Item(new SearchRequest(SearchRequest.Types.Track, query.Trim())
            {
                Limit = SearchConstants.PageSize,
                Offset = offset,
            }, cancellationToken);
            var items = result.Tracks?.Items ?? [];
            return new SearchPage(
                items.Where(track => !string.IsNullOrEmpty(track.Uri)).Select(track => MapTrack(track, 0)).ToArray(),
                offset + items.Count,
                items.Count > 0 && !string.IsNullOrEmpty(result.Tracks?.Next));
        }

        public async Task<IReadOnlyList<PlaylistInfo>> GetSearchPlaylistsAsync(CancellationToken cancellationToken)
        {
            var client = await GetClientAsync(cancellationToken);
            var user = await client.UserProfile.Current(cancellationToken);
            var result = new List<PlaylistInfo>();
            var offset = 0;
            while (true)
            {
                var page = await client.Playlists.CurrentUsers(new PlaylistCurrentUsersRequest
                {
                    Limit = PageSize,
                    Offset = offset,
                }, cancellationToken);
                var items = page.Items ?? [];
                foreach (var item in items.Where(item => item is not null && !string.IsNullOrEmpty(item.Id)))
                {
                    RegisterSnapshot(item.Id!, item.SnapshotId);
                    result.Add(new PlaylistInfo(
                        item.Id!,
                        item.Uri ?? $"spotify:playlist:{item.Id}",
                        item.Name ?? PlaybackConstants.UnnamedPlaylist,
                        item.Owner?.DisplayName ?? string.Empty,
                        item.Images?.FirstOrDefault()?.Url,
                        item.SnapshotId,
                        (!string.IsNullOrEmpty(user.Id) && item.Owner?.Id == user.Id) || item.Collaborative == true));
                }

                if (items.Count == 0 || string.IsNullOrEmpty(page.Next))
                {
                    return result;
                }
                offset += items.Count;
            }
        }

        public async Task<IReadOnlyList<TrackInfo>> GetSearchPlaylistTracksAsync(PlaylistInfo playlist, CancellationToken cancellationToken)
        {
            await EnsurePlaylistFreshAsync(playlist.Id, cancellationToken);
            var index = await GetTrackIndexAsync(playlist.Id, cancellationToken);
            return index.Tracks;
        }

        public Task PlayTrackAsync(TrackInfo track, CancellationToken cancellationToken) =>
            StartPlaybackAsync(null, [track], 0, cancellationToken);

        public async Task AddTrackAsync(PlaylistInfo playlist, string trackUri, CancellationToken cancellationToken)
        {
            var client = await GetClientAsync(cancellationToken);
            var result = await client.Playlists.AddPlaylistItems(playlist.Id, new PlaylistAddItemsRequest([trackUri]), cancellationToken);
            RegisterSnapshot(playlist.Id, result.SnapshotId);
            PlaylistChanged?.Invoke(this, playlist.Id);
        }

        private async Task StartPlaybackAsync(string? playlistUri, TrackInfo[]? queue, int? queuePosition, CancellationToken cancellationToken, string? expectedTrackUri = null)
        {
            if (_playback is null)
            {
                throw new InvalidOperationException(StreamingConstants.Unsupported);
            }

            await GetClientAsync(cancellationToken);
            var deviceId = await _playback.GetDeviceAsync(GetAccessTokenAsync, cancellationToken);
            var client = await GetClientAsync(cancellationToken);
            await _playback.PrepareStartAsync(cancellationToken);
            var previousContext = _queueContext;
            var playbackStarted = false;
            expectedTrackUri ??= queue is { Length: > 0 } && queuePosition is >= 0 && queuePosition < queue.Length ? queue[queuePosition.Value].Uri : null;
            var confirmation = expectedTrackUri is null ? null : new PlaybackStartConfirmation(playlistUri, expectedTrackUri);
            _playbackStart?.Cancel();
            _playbackStart = confirmation;
            _queueContext = new PlaybackQueueContext(playlistUri, queue?.Select(track => track.Uri));
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        await client.Player.ResumePlayback(new PlayerResumePlaybackRequest
                        {
                            DeviceId = deviceId,
                            ContextUri = queue is null ? playlistUri : null,
                            Uris = queue?.Select(track => track.Uri).ToList(),
                            OffsetParam = queuePosition.HasValue ? new PlayerResumePlaybackRequest.Offset { Position = queuePosition.Value } : null,
                            PositionMs = 0,
                        }, cancellationToken);
                        break;
                    }
                    catch (APIException exception) when (exception.Response?.StatusCode == HttpStatusCode.NotFound && attempt == 0)
                    {
                        _playback.Reset();
                        _shuffleState = null;
                        _repeatState = null;
                        deviceId = await _playback.GetDeviceAsync(GetAccessTokenAsync, cancellationToken);
                        client = await GetClientAsync(cancellationToken);
                    }
                }
                playbackStarted = true;
                if (confirmation is not null)
                {
                    confirmation.IsAccepted = true;
                    _playback.RefreshState(expectedTrackUri);
                    await confirmation.Ready.WaitAsync(TimeSpan.FromSeconds(StreamingConstants.ConnectionTimeoutSeconds), cancellationToken);
                }
                if (_shuffleState != _shuffleRequested)
                {
                    await client.Player.SetShuffle(new PlayerShuffleRequest(_shuffleRequested) { DeviceId = deviceId }, cancellationToken);
                    _shuffleState = _shuffleRequested;
                }
                if (_repeatState != _repeatRequested)
                {
                    await ApplyRepeatAsync(client, deviceId, _repeatRequested, cancellationToken);
                    _repeatState = _repeatRequested;
                }
            }
            catch (APIException exception) when (exception.Response?.StatusCode == HttpStatusCode.NotFound && !playbackStarted)
            {
                _queueContext = null;
                _shuffleState = null;
                _repeatState = null;
                _playback.Reset();
                throw new InvalidOperationException(StreamingConstants.DeviceUnavailable);
            }
            catch (APIException) when (playbackStarted && (confirmation is null || confirmation.Ready.IsCompletedSuccessfully))
            {
                PlaybackWarning?.Invoke(this, StreamingConstants.ModesFailed);
            }
            catch
            {
                if (!playbackStarted)
                {
                    _queueContext = previousContext;
                }
                throw;
            }
            finally
            {
                _playback.RefreshState();
                if (ReferenceEquals(_playbackStart, confirmation))
                {
                    _playbackStart = null;
                }
            }
        }
    }
}

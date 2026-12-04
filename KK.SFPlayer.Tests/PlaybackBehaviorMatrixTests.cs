using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.ViewModels;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed partial class SpotifyIntegrationTests
    {
        public static IEnumerable<object[]> PlaybackTransitionCases()
        {
            for (var sort = 0; sort < 6; sort++)
            {
                foreach (var modes in new[] { (false, 0), (true, 0), (false, 1), (false, 2) })
                {
                    yield return [sort, modes.Item1, modes.Item2];
                }
            }
        }

        [Theory]
        [MemberData(nameof(PlaybackTransitionCases))]
        public async Task Matrix_SearchNextNextOtherCoverUsesTheNewPlaylist(int sort, bool shuffle, int repeat)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(sort, shuffle, repeat);
            await scenario.InitializeAsync();
            var firstPosition = sort is 1 or 3 or 4 ? 5 : 0;
            scenario.Model.Search.Open();
            scenario.Model.Search.Query = "spotify:track:a" + firstPosition;
            await scenario.Model.Search.Completion;
            await scenario.Model.Search.PlayResultCommand.ExecuteAsync(Assert.Single(scenario.Model.Search.Results));
            Assert.Equal("spotify:playlist:A", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal("A", scenario.Model.Playback.PlaylistName);

            await scenario.Model.Playback.NextTrackCommand.ExecuteAsync(null);
            await scenario.Model.Playback.NextTrackCommand.ExecuteAsync(null);
            Assert.Equal("spotify:playlist:A", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal("A", scenario.Model.Playback.PlaylistName);
            var requests = scenario.PlayRequests;
            var target = scenario.Model.Library.Playlists.Single(playlist => playlist.Id == "B");
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(target);

            Assert.Equal(requests + 1, scenario.PlayRequests);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal("B", scenario.Model.Playback.PlaylistName);
            Assert.Equal("spotify:track:b" + firstPosition, scenario.Model.Playback.CurrentTrackUri);
            Assert.Equal(scenario.Model.Playback.CurrentTrackUri, scenario.ActualTrackUri);
            Assert.True(scenario.Model.Playback.IsPlaying);
            Assert.Equal(shuffle, scenario.Model.Playback.ShuffleEnabled);
            Assert.Equal(repeat, scenario.Model.Playback.RepeatMode);
            Assert.Equal(0, scenario.Context.Playback.ToggleCount);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Matrix_RestoredSdkStateDoesNotResumeAnOldTrackOnFirstPlay(bool cover)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(1);
            await scenario.InitializeAsync();
            scenario.Context.Playback.PublishPlaying(false);
            scenario.Context.Playback.PublishProgress(new PlaybackProgress(45000, 140000, true, "spotify:track:a2", "spotify:playlist:A"));
            if (cover)
            {
                await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            }
            else
            {
                await scenario.Model.Playback.TogglePlaybackCommand.ExecuteAsync(null);
            }
            Assert.Equal("spotify:track:a5", scenario.ActualTrackUri);
            Assert.Equal(1, scenario.PlayRequests);
            Assert.Equal(0, scenario.Context.Playback.ToggleCount);
        }

        [Fact]
        public async Task Matrix_CurrentCoverPausesAndResumesWithoutRestartingQueue()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(1);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            await scenario.Model.Playback.NextTrackCommand.ExecuteAsync(null);
            var track = scenario.ActualTrackUri;
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            Assert.False(scenario.Model.Playback.IsPlaying);
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            Assert.True(scenario.Model.Playback.IsPlaying);
            Assert.Equal(track, scenario.ActualTrackUri);
            Assert.Equal(1, scenario.PlayRequests);
        }

        [Fact]
        public async Task Matrix_StandaloneSearchThenOtherCoverReplacesStandaloneContext()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(1);
            await scenario.InitializeAsync();
            scenario.Model.Search.Open();
            scenario.Model.Search.Query = "spotify:track:outside";
            await scenario.Model.Search.Completion;
            await scenario.Model.Search.PlayResultCommand.ExecuteAsync(Assert.Single(scenario.Model.Search.Results));
            Assert.Null(scenario.Model.Playback.CurrentPlaylistUri);
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal("spotify:track:b5", scenario.ActualTrackUri);
        }

        [Fact]
        public async Task Matrix_SharedSearchTrackPrefersTheCurrentPlaylist()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(1);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            scenario.Model.Search.Open();
            scenario.Model.Search.Query = "spotify:track:shared";
            await scenario.Model.Search.Completion;
            await scenario.Model.Search.PlayResultCommand.ExecuteAsync(Assert.Single(scenario.Model.Search.Results));
            Assert.Equal("spotify:track:shared", scenario.ActualTrackUri);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
        }

        [Theory]
        [InlineData(0, 1, 5)]
        [InlineData(1, 0, 0)]
        [InlineData(4, 2, 0)]
        [InlineData(2, 5, 0)]
        public async Task Matrix_DifferentPlaylistUsesItsOwnSort(int firstSort, int secondSort, int expectedPosition)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(firstSort);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            scenario.Model.Library.SetSort("B", secondSort);
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            Assert.Equal("spotify:track:b" + expectedPosition, scenario.ActualTrackUri);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
        }

        [Fact]
        public async Task Matrix_SeekFromSharedSongInAIsNotCommittedAfterStartingTheSameSongInB()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(0);
            await scenario.InitializeAsync();
            await scenario.Model.Playlist.OpenAsync(scenario.Model.Library.Playlists[0]);
            await scenario.Model.Playlist.PlayTrackCommand.ExecuteAsync(scenario.Model.Playlist.Tracks.Single(track => track.Uri == "spotify:track:shared"));
            scenario.Model.Playback.BeginSeek();
            scenario.Model.Playback.PositionMs = 60000;
            await scenario.Model.Playlist.OpenAsync(scenario.Model.Library.Playlists[1]);
            await scenario.Model.Playlist.PlayTrackCommand.ExecuteAsync(scenario.Model.Playlist.Tracks.Single(track => track.Uri == "spotify:track:shared"));
            scenario.Model.Playback.CommitSeek();
            Assert.Empty(scenario.Context.Playback.Seeks);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
        }

        [Fact]
        public async Task Matrix_BrowsingAndChangingSortDoNotReplaceThePlayingQueue()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(0);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            await scenario.Model.Playlist.OpenAsync(scenario.Model.Library.Playlists[1]);
            scenario.Model.Playlist.SelectedSort = 1;
            await scenario.Model.Playlist.SortLoadingTask;
            await scenario.Model.Playback.NextTrackCommand.ExecuteAsync(null);
            Assert.Equal("spotify:playlist:A", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal("spotify:track:shared", scenario.ActualTrackUri);
            Assert.Equal(1, scenario.PlayRequests);
        }

        [Fact]
        public async Task Matrix_NewPlayWaitsForPreviouslySentTransportCommands()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(0);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            scenario.Context.Playback.StartBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var start = scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            Assert.Equal(1, scenario.PlayRequests);
            Assert.False(start.IsCompleted);
            Assert.False(scenario.Model.Library.PlayCardCommand.CanExecute(scenario.Model.Library.Playlists[0]));
            scenario.Context.Playback.StartBarrier.SetResult();
            await start;
            Assert.Equal(2, scenario.PlayRequests);
            Assert.Equal("spotify:track:b0", scenario.ActualTrackUri);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public async Task Matrix_ExplicitTrackThenNextPreviousKeepsTheSelectedPlaylist(int sort)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(sort);
            await scenario.InitializeAsync();
            await scenario.Model.Playlist.OpenAsync(scenario.Model.Library.Playlists[1]);
            var track = scenario.Model.Playlist.Tracks[2];
            await scenario.Model.Playlist.PlayTrackCommand.ExecuteAsync(track);
            await scenario.Model.Playback.NextTrackCommand.ExecuteAsync(null);
            await scenario.Model.Playback.PreviousTrackCommand.ExecuteAsync(null);
            Assert.Equal(track.Uri, scenario.ActualTrackUri);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal(1, scenario.PlayRequests);
            using var body = JsonDocument.Parse(scenario.Context.Handler.Requests.Single(request => request.Path == "/v1/me/player/play").Body);
            Assert.Equal(0, body.RootElement.GetProperty("position_ms").GetInt32());
        }

        [Fact]
        public async Task Matrix_PendingModeChangeFinishesBeforeAnotherPlaylistStarts()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(1);
            await scenario.InitializeAsync();
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[0]);
            await scenario.Context.Player.GetSortedTrackPageAsync("B", 1, 0, CancellationToken.None);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            scenario.Context.Handler.AsyncResponse = async (request, token) =>
            {
                if (request.Path == "/v1/me/player/shuffle")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            };
            var mode = scenario.Model.Playback.ToggleShuffleCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var start = scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            Assert.Equal(1, scenario.PlayRequests);
            scenario.Context.Handler.AsyncResponse = null;
            release.SetResult();
            await Task.WhenAll(mode, start);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.True(scenario.Model.Playback.ShuffleEnabled);
            Assert.Equal(2, scenario.PlayRequests);
        }

        [Fact]
        public async Task Matrix_ModeRestoreFailureDoesNotDisconnectAConfirmedTrack()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var scenario = new PlaybackScenario(0, true, 0);
            await scenario.InitializeAsync();
            scenario.FailModes = true;
            await scenario.Model.Library.PlayCardCommand.ExecuteAsync(scenario.Model.Library.Playlists[1]);
            Assert.Equal(0, scenario.Context.Playback.ResetCount);
            Assert.True(scenario.Model.Playback.HasStartedPlayback);
            Assert.True(scenario.Model.Playback.IsPlaying);
            Assert.Equal("spotify:playlist:B", scenario.Model.Playback.CurrentPlaylistUri);
            Assert.Equal(StreamingConstants.ModesFailed, scenario.Model.State.Status);
        }

        private sealed class PlaybackScenario : IDisposable
        {
            private readonly int _sort;
            private readonly bool _shuffle;
            private readonly int _repeat;
            private readonly Dictionary<string, TrackInfo[]> _playlists = new()
            {
                ["A"] = Tracks("a"),
                ["B"] = Tracks("b"),
            };
            private TrackInfo[] _queue = [];
            private int _position;
            private string? _sdkContext;
            private bool _explicitQueue;

            public PlaybackScenario(int sort, bool shuffle = false, int repeat = 0)
            {
                _sort = sort;
                _shuffle = shuffle;
                _repeat = repeat;
                Context = new TestContext(Respond);
                Context.Handler.PlaybackStarted = (_, _) => Publish();
                Context.Playback.NextRequested = () =>
                {
                    _position = (_position + 1) % _queue.Length;
                    if (_explicitQueue)
                    {
                        _sdkContext = "spotify:playlist:B";
                    }
                    Publish();
                };
                Context.Playback.PreviousRequested = () =>
                {
                    _position = Math.Max(0, _position - 1);
                    Publish();
                };
                Model = new MainViewModel(Context.Player, Context.Store, Context.Startup);
            }

            public TestContext Context { get; }

            public MainViewModel Model { get; }

            public int PlayRequests { get; private set; }

            public bool FailModes { get; set; }

            public string ActualTrackUri => _queue[_position].Uri;

            public async Task InitializeAsync()
            {
                Context.SeedToken(false);
                Context.Store.Save(Context.Store.Load() with
                {
                    PlaylistSorts = new() { ["A"] = _sort, ["B"] = _sort },
                    ShuffleEnabled = _shuffle,
                    RepeatMode = _repeat,
                });
                await Model.InitializeAsync();
            }

            public void Dispose()
            {
                Model.Dispose();
                Context.Dispose();
            }

            private HttpResponseMessage Respond(CapturedRequest request)
            {
                if (request.Path == "/v1/me")
                {
                    return Json("""{"id":"owner"}""");
                }
                if (request.Path == "/v1/me/playlists")
                {
                    return Json(JsonSerializer.Serialize(new
                    {
                        items = _playlists.Keys.Select(id => new { id, uri = "spotify:playlist:" + id, name = id, snapshot_id = "v1", owner = new { id = "owner" } }),
                        next = (string?)null,
                    }));
                }
                if (request.Path.StartsWith("/v1/playlists/", StringComparison.Ordinal))
                {
                    var id = request.Path.Split('/')[3];
                    return request.Path.EndsWith("/items", StringComparison.Ordinal) ? Json(JsonSerializer.Serialize(new
                    {
                        items = _playlists[id].Select(track => new { added_at = track.AddedAt, item = TrackObject(track) }),
                        total = _playlists[id].Length,
                        next = (string?)null,
                    })) : Json(JsonSerializer.Serialize(new { id, uri = "spotify:playlist:" + id, name = id, snapshot_id = "v1", images = Array.Empty<object>() }));
                }
                if (request.Path == "/v1/search")
                {
                    var query = Uri.UnescapeDataString(request.Query);
                    var track = _playlists.Values.SelectMany(tracks => tracks).FirstOrDefault(track => query.Contains(track.Uri, StringComparison.Ordinal)) ??
                        new TrackInfo("spotify:track:outside", "Outside", "Artist", "2:00", null, 0, 120000);
                    return Json(JsonSerializer.Serialize(new { tracks = new { items = new[] { TrackObject(track) }, next = (string?)null } }));
                }
                if (request.Path == "/v1/me/player/play")
                {
                    PlayRequests++;
                    using var json = JsonDocument.Parse(request.Body);
                    var body = json.RootElement;
                    _explicitQueue = body.TryGetProperty("uris", out var uris);
                    _sdkContext = body.TryGetProperty("context_uri", out var context) ? context.GetString() : null;
                    _queue = _explicitQueue ? uris.EnumerateArray().Select(uri =>
                        _playlists.Values.SelectMany(tracks => tracks).FirstOrDefault(track => track.Uri == uri.GetString()) ??
                        new TrackInfo(uri.GetString()!, "Outside", "Artist", "2:00", null, 0, 120000)).ToArray() :
                        _playlists[_sdkContext!.Split(':')[2]];
                    _position = body.TryGetProperty("offset", out var offset) ? offset.GetProperty("position").GetInt32() : 0;
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                if (request.Path is "/v1/me/player/shuffle" or "/v1/me/player/repeat")
                {
                    return FailModes ? Json("""{"error":{"status":404,"message":"Mode unavailable"}}""", HttpStatusCode.NotFound) :
                        new HttpResponseMessage(HttpStatusCode.NoContent);
                }
                throw new InvalidOperationException(request.Path);
            }

            private void Publish()
            {
                var track = _queue[_position];
                Context.Playback.PublishPlaying(true);
                Context.Playback.PublishProgress(new PlaybackProgress(0, track.DurationMs, true, track.Uri, _sdkContext, track.Name, track.Artists));
            }

            private static object TrackObject(TrackInfo track) => new
            {
                type = "track",
                uri = track.Uri,
                name = track.Name,
                duration_ms = track.DurationMs,
                artists = new[] { new { name = track.Artists } },
            };

            private static TrackInfo[] Tracks(string prefix) => Enumerable.Range(0, 6).Select(index =>
                new TrackInfo("spotify:track:" + (index == 1 ? "shared" : prefix + index), (5 - index) + " Song", "Artist " + (index % 2 == 0 ? index : 10 - index),
                    "2:00", null, index, 140000 - index * 5000, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(index))).ToArray();
        }
    }
}

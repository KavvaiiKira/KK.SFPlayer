using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.Services;
using KK.SFPlayer.ViewModels;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed partial class SpotifyIntegrationTests
    {
        [Fact]
        public async Task ReopeningSearchReusesResultsButStillChecksPlaylistVersions()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json("""{"items":[],"next":null}"""),
                "/v1/search" => Json("""{"tracks":{"items":[""" + TrackJson + """],"next":null}}"""),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            using var model = new MainViewModel(context.Player, context.Store, context.Startup);
            await model.InitializeAsync();
            model.Search.Open();
            model.Search.Query = "track";
            await model.Search.Completion;
            var result = Assert.Single(model.Search.Results);
            model.Search.Close();
            Assert.Same(result, Assert.Single(model.Search.Results));

            model.Search.Open();
            await model.Search.Completion;

            Assert.Same(result, Assert.Single(model.Search.Results));
            Assert.Single(context.Handler.Requests, request => request.Path == "/v1/search");
            Assert.Equal(3, context.Handler.Requests.Count(request => request.Path == "/v1/me/playlists"));
            model.Search.Reset();
            Assert.Empty(model.Search.Results);
        }

        [Fact]
        public async Task NewSearchIgnoresLateResponseAndClosingClearsResults()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json("""{"items":[],"next":null}"""),
                _ => throw new InvalidOperationException(request.Path),
            });
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Handler.AsyncResponse = async (request, _) =>
            {
                if (request.Path != "/v1/search")
                {
                    return request.Path == "/v1/me" ? Json("""{"id":"owner"}""") : Json("""{"items":[],"next":null}""");
                }
                if (request.Query.Contains("old", StringComparison.Ordinal))
                {
                    started.TrySetResult();
                    await release.Task;
                }
                var uri = request.Query.Contains("old", StringComparison.Ordinal) ? "old" : "new";
                return Json("""{"tracks":{"items":[""" + TrackJson.Replace("spotify:track:one", "spotify:track:" + uri) + """],"next":null}}""");
            };
            context.SeedToken(false);
            using var model = new MainViewModel(context.Player, context.Store, context.Startup);
            await model.InitializeAsync();
            model.Search.Open();
            model.Search.Query = "old";
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));

            model.Search.Query = "new";
            release.SetResult();
            await model.Search.Completion;

            Assert.Equal("spotify:track:new", Assert.Single(model.Search.Results).Track.Uri);
            Assert.False(model.Search.IsSearching);
            model.Search.Query = "cancel before debounce";
            model.Search.Close();
            await model.Search.Completion;
            Assert.Empty(model.Search.Results);
            Assert.False(model.Search.IsOpen);
            Assert.False(model.Search.IsSearching);
            Assert.DoesNotContain(context.Handler.Requests, request => request.Path == "/v1/search" && request.Query.Contains("cancel", StringComparison.Ordinal));
        }

        [Fact]
        public async Task SearchResultUsesPlaylistSortAndRemainsVisibleAndHighlighted()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json("""{"items":[{"id":"demo","uri":"spotify:playlist:demo","name":"Demo","owner":{"id":"owner"},"snapshot_id":"v1"}],"next":null}"""),
                "/v1/playlists/demo/items" => CacheTracks(["z", "a"]),
                "/v1/search" => Json("""{"tracks":{"items":[""" + TrackJson.Replace("spotify:track:one", "spotify:track:z") + """],"next":null}}"""),
                "/v1/me/player/play" or "/v1/me/player/shuffle" or "/v1/me/player/repeat" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            context.Store.Save(context.Store.Load() with { PlaylistSorts = new() { ["demo"] = 1 }, RepeatMode = 1 });
            using var model = new MainViewModel(context.Player, context.Store, context.Startup);
            await model.InitializeAsync();
            model.Search.Open();
            model.Search.Query = "found";
            await model.Search.Completion;
            var result = Assert.Single(model.Search.Results);
            Assert.True(result.HasPlaylist);

            await model.Search.PlayResultCommand.ExecuteAsync(result);

            Assert.True(model.Search.IsOpen);
            Assert.True(result.IsCurrent);
            Assert.True(result.IsPlaying);
            Assert.Equal("spotify:playlist:demo", model.Playback.CurrentPlaylistUri);
            Assert.Equal(1, model.Playback.RepeatMode);
            using var body = JsonDocument.Parse(context.Handler.Requests.Last(request => request.Path == "/v1/me/player/play").Body);
            Assert.Equal("spotify:track:a", body.RootElement.GetProperty("uris")[0].GetString());
            Assert.Equal("spotify:track:z", body.RootElement.GetProperty("uris")[1].GetString());
            Assert.Equal(1, body.RootElement.GetProperty("offset").GetProperty("position").GetInt32());
            Assert.False(model.Search.CanAddCurrentTrack);
        }

        [Fact]
        public async Task AddingStandaloneResultUpdatesMembershipWithoutRestartingPlayback()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            var added = false;
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json($$"""{"items":[{"id":"demo","uri":"spotify:playlist:demo","name":"Demo","owner":{"id":"owner"},"snapshot_id":"{{(added ? "v2" : "v1")}}"}],"next":null}"""),
                "/v1/playlists/demo/items" when request.Method == HttpMethod.Post => Added(),
                "/v1/playlists/demo/items" => CacheTracks(added ? ["found"] : []),
                "/v1/search" => Json("""{"tracks":{"items":[""" + TrackJson.Replace("spotify:track:one", "spotify:track:found") + """],"next":null}}"""),
                "/v1/me/player/play" or "/v1/me/player/shuffle" or "/v1/me/player/repeat" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => throw new InvalidOperationException(request.Path),
            });
            HttpResponseMessage Added()
            {
                added = true;
                return Json("""{"snapshot_id":"v2","items":[]}""", HttpStatusCode.Created);
            }
            context.SeedToken(false);
            using var model = new MainViewModel(context.Player, context.Store, context.Startup);
            await model.InitializeAsync();
            model.Search.Open();
            model.Search.Query = "found";
            await model.Search.Completion;
            await model.Search.PlayResultCommand.ExecuteAsync(Assert.Single(model.Search.Results));
            Assert.True(model.Search.CanAddCurrentTrack);
            model.Search.OpenPickerCommand.Execute(null);
            Assert.True(model.Search.IsPickerOpen);

            await model.Search.AddToPlaylistCommand.ExecuteAsync(Assert.Single(model.Search.WritablePlaylists));
            await model.Search.Completion;

            Assert.True(added);
            Assert.False(model.Search.IsPickerOpen);
            Assert.False(model.Search.CanAddCurrentTrack);
            Assert.Null(model.Playback.CurrentPlaylistUri);
            Assert.Single(context.Handler.Requests, request => request.Path == "/v1/me/player/play");
            model.Search.Open();
            await model.Search.Completion;
            Assert.True(Assert.Single(model.Search.Results).HasPlaylist);
        }

        [Fact]
        public async Task SearchReturnsArtworkDurationAndTenItemPages()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/search" => Json("""{"tracks":{"items":[""" + TrackJson + """],"next":"next-page"}}"""),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);

            var result = await context.Player.SearchTracksAsync(" Test artist ", 10, CancellationToken.None);

            var track = Assert.Single(result.Tracks);
            Assert.Equal("3:05", track.Duration);
            Assert.Equal("https://example.com/cover.png", track.ImageUrl);
            Assert.True(result.HasMore);
            Assert.Equal(11, result.NextOffset);
            var request = Assert.Single(context.Handler.Requests, item => item.Path == "/v1/search");
            Assert.Contains("limit=10", request.Query);
            Assert.Contains("offset=10", request.Query);
        }

        [Fact]
        public async Task MembershipChecksApiVersionsAndReloadsOnlyChangedPlaylists()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            var version = "v1";
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json($$"""{"items":[{"id":"demo","uri":"spotify:playlist:demo","name":"Demo","owner":{"id":"owner"},"snapshot_id":"{{version}}"}],"next":null}"""),
                "/v1/playlists/demo/items" => CacheTracks([version]),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            var membership = new PlaylistMembershipService(context.Player);

            await membership.RefreshAsync(CancellationToken.None);
            Assert.True(membership.IsComplete);
            Assert.True(Assert.Single(membership.Playlists).CanEdit);
            var first = Assert.Single(membership.Find("spotify:track:v1"));
            Assert.Equal("Demo", first.Playlist.Name);
            await membership.RefreshAsync(CancellationToken.None);
            Assert.Single(context.Handler.Requests, request => request.Path.EndsWith("/items", StringComparison.Ordinal));

            version = "v2";
            await membership.RefreshAsync(CancellationToken.None);

            Assert.Empty(membership.Find("spotify:track:v1"));
            Assert.Single(membership.Find("spotify:track:v2"));
            Assert.Equal(2, context.Handler.Requests.Count(request => request.Path.EndsWith("/items", StringComparison.Ordinal)));
            Assert.Equal(3, context.Handler.Requests.Count(request => request.Path == "/v1/me/playlists"));
        }

        [Fact]
        public async Task UnreadablePlaylistDoesNotProduceFalseCompleteMembership()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me" => Json("""{"id":"owner"}"""),
                "/v1/me/playlists" => Json("""{"items":[{"id":"foreign","owner":{"id":"other"},"snapshot_id":"v1"}],"next":null}"""),
                "/v1/playlists/foreign/items" => Json("""{"error":{"status":403,"message":"Forbidden"}}""", HttpStatusCode.Forbidden),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            var membership = new PlaylistMembershipService(context.Player);

            await membership.RefreshAsync(CancellationToken.None);

            Assert.False(membership.IsComplete);
            Assert.True(membership.IsReady);
            Assert.False(membership.IsChecking);
            Assert.False(Assert.Single(membership.Playlists).CanEdit);
        }

        [Fact]
        public async Task StandaloneSearchPlaybackClearsPreviousPlaylistAndKeepsModes()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me/player/play" or "/v1/me/player/shuffle" or "/v1/me/player/repeat" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            context.Store.Save(context.Store.Load() with { ShuffleEnabled = true });
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            await context.Player.PlayAsync("spotify:playlist:old", 0, CancellationToken.None);
            PlaybackProgress? received = null;
            context.Player.ProgressChanged += (_, progress) => received = progress;

            await context.Player.PlayTrackAsync(new TrackInfo("spotify:track:found", "Found", "Artist", "3:00", null, 0), CancellationToken.None);

            var request = context.Handler.Requests.Last(item => item.Path == "/v1/me/player/play");
            using var body = JsonDocument.Parse(request.Body);
            Assert.False(body.RootElement.TryGetProperty("context_uri", out _));
            Assert.Equal("spotify:track:found", body.RootElement.GetProperty("uris")[0].GetString());
            Assert.NotNull(received);
            Assert.Null(received.ContextUri);
            Assert.Contains(context.Handler.Requests, item => item.Path == "/v1/me/player/shuffle" && item.Query.Contains("state=true"));
        }

        [Fact]
        public async Task AddingTrackUsesItemsEndpoint()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/playlists/demo/items" when request.Method == HttpMethod.Post => Json("""{"snapshot_id":"v2","items":[]}""", HttpStatusCode.Created),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            var playlist = new PlaylistInfo("demo", "spotify:playlist:demo", "Demo", "Owner", null);

            await context.Player.AddTrackAsync(playlist, "spotify:track:found", CancellationToken.None);

            var request = Assert.Single(context.Handler.Requests, item => item.Method == HttpMethod.Post);
            Assert.Equal("/v1/playlists/demo/items", request.Path);
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal("spotify:track:found", body.RootElement.GetProperty("uris")[0].GetString());
        }
    }
}

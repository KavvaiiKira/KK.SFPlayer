using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.ViewModels;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed partial class SpotifyIntegrationTests
    {
        [Fact]
        public async Task SharedTrackFromPreviousPlaylistCannotConfirmNewPlaylistStart()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            using var context = new TestContext(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            context.Handler.PlaybackStarted = null;
            context.Playback.PublishPlaying(true);
            context.Playback.PublishProgress(new PlaybackProgress(12000, 180000, true, "spotify:track:shared", "spotify:playlist:old"));
            using var state = new PlayerUiState { IsConnected = true };
            using var playback = new PlaybackViewModel(context.Player, state, () => Task.CompletedTask, () => true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var track = new TrackInfo("spotify:track:shared", "Shared", "Artist", "3:00", null, 0, 180000);

            var start = playback.PlayAsync("spotify:playlist:selected", track, 0, timeout.Token);

            Assert.False(start.IsCompleted);
            Assert.True(playback.IsLoading);
            Assert.Equal("spotify:playlist:selected", playback.CurrentPlaylistUri);
            Assert.Single(context.Handler.Requests, request => request.Path == "/v1/me/player/play");
            Assert.DoesNotContain(context.Handler.Requests, request => request.Path is "/v1/me/player/shuffle" or "/v1/me/player/repeat");
            context.Playback.PublishPlaying(true);
            context.Playback.PublishProgress(new PlaybackProgress(60000, 180000, true, track.Uri, "spotify:playlist:selected"));
            Assert.False(start.IsCompleted);
            context.Playback.PublishProgress(new PlaybackProgress(0, 180000, true, track.Uri, "spotify:playlist:selected"));
            await start;

            Assert.False(playback.IsLoading);
            Assert.Equal("spotify:playlist:selected", playback.CurrentPlaylistUri);
            Assert.Contains(context.Handler.Requests, request => request.Path == "/v1/me/player/shuffle");
        }

        [Fact]
        public async Task PendingPlaylistDoesNotBorrowPlayingFlagOrPositionFromThePreviousTrack()
        {
            using var context = new TestContext(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
            context.SeedToken(false);
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            context.Handler.PlaybackStarted = null;
            using var state = new PlayerUiState { IsConnected = true };
            using var playback = new PlaybackViewModel(context.Player, state, () => Task.CompletedTask, () => true);
            var track = new TrackInfo("spotify:track:selected", "Selected", "Artist", "3:00", null, 0, 180000);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));

            var start = playback.PlayAsync("spotify:playlist:B", track, 0, timeout.Token);
            context.Playback.PublishPlaying(true);
            context.Playback.PublishProgress(new PlaybackProgress(45000, 180000, true, "spotify:track:old", "spotify:playlist:A"));

            Assert.False(playback.IsPlaying);
            Assert.Equal(0, playback.PositionMs);
            Assert.False(start.IsCompleted);
            context.Playback.PublishProgress(new PlaybackProgress(60000, 180000, true, track.Uri, "spotify:playlist:B"));
            Assert.False(playback.IsPlaying);
            Assert.Equal(0, playback.PositionMs);
            context.Playback.PublishProgress(new PlaybackProgress(0, 180000, true, track.Uri, "spotify:playlist:B"));
            await start;
            Assert.True(playback.IsSessionPlaying);
        }
    }
}

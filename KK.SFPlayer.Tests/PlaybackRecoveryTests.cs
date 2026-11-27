using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed partial class SpotifyIntegrationTests
    {
        [Theory]
        [InlineData(true, 0)]
        [InlineData(false, 1)]
        public async Task FirstPlayReconnectsOnceWhenSpotifyHasNotRegisteredTheDevice(bool shuffle, int repeat)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }
            var attempts = 0;
            using var context = new TestContext(request => request.Path switch
            {
                "/v1/me/player/play" when ++attempts == 1 => Json("""{"error":{"status":404,"message":"No active device"}}""", HttpStatusCode.NotFound),
                "/v1/me/player/play" or "/v1/me/player/shuffle" or "/v1/me/player/repeat" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => throw new InvalidOperationException(request.Path),
            });
            context.SeedToken(false);
            context.Store.Save(context.Store.Load() with { ShuffleEnabled = shuffle, RepeatMode = repeat });
            await context.Player.RestoreAsync(ClientId, CancellationToken.None);
            var deviceRequests = context.Playback.DeviceRequests;

            await context.Player.PlayAsync("spotify:playlist:demo", 7, CancellationToken.None);

            Assert.Equal(2, attempts);
            Assert.Equal(1, context.Playback.ResetCount);
            Assert.Equal(deviceRequests + 2, context.Playback.DeviceRequests);
            var plays = context.Handler.Requests.Where(request => request.Path == "/v1/me/player/play").ToArray();
            Assert.Equal(2, plays.Length);
            Assert.Equal(plays[0].Body, plays[1].Body);
            Assert.All(plays, request => Assert.Contains("device_id=local-device", request.Query));
            using var body = JsonDocument.Parse(plays[1].Body);
            Assert.Equal("spotify:playlist:demo", body.RootElement.GetProperty("context_uri").GetString());
            Assert.Equal(7, body.RootElement.GetProperty("offset").GetProperty("position").GetInt32());
            Assert.Contains(context.Handler.Requests, request => request.Path == "/v1/me/player/shuffle" &&
                request.Query.Contains(shuffle ? "state=true" : "state=false", StringComparison.Ordinal));
            Assert.Contains(context.Handler.Requests, request => request.Path == "/v1/me/player/repeat" &&
                request.Query.Contains(repeat == 1 ? "state=context" : "state=off", StringComparison.Ordinal));
        }
    }
}

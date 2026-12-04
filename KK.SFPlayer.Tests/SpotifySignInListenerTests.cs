using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Services;
using KK.SFPlayer.ViewModels;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed class SpotifySignInListenerTests
    {
        [Fact]
        public async Task AutomaticPortIsReservedAndCallbackIsReachable()
        {
            using var first = SpotifySignInListener.Start(0);
            using var second = SpotifySignInListener.Start(0);
            Assert.NotEqual(first.CallbackUri.Port, second.CallbackUri.Port);
            Assert.Equal("127.0.0.1", first.CallbackUri.Host);
            Assert.Equal(new Uri(AuthenticationConstants.RedirectUri).AbsolutePath, first.CallbackUri.AbsolutePath);
            Assert.Throws<InvalidOperationException>(() => SpotifySignInListener.Start(first.CallbackUri.Port));

            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var callback = first.WaitForCodeAsync("expected", timeout.Token);
            using var invalid = await client.GetAsync(first.CallbackUri + "?state=wrong&code=bad", timeout.Token);
            Assert.Equal(400, (int)invalid.StatusCode);
            Assert.False(callback.IsCompleted);
            using var response = await client.GetAsync(first.CallbackUri + "?state=expected&code=valid", timeout.Token);
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal("valid", await callback);
        }

        [Fact]
        public void ManualPortIsUsedAndReleasedOnClose()
        {
            int port;
            using (var automatic = SpotifySignInListener.Start(0))
            {
                port = automatic.CallbackUri.Port;
            }

            using (var manual = SpotifySignInListener.Start(port))
            {
                Assert.Equal(port, manual.CallbackUri.Port);
            }

            using var reopened = SpotifySignInListener.Start(port);
            Assert.Equal(port, reopened.CallbackUri.Port);
        }

        [Fact]
        public async Task DeniedAuthorizationIsReported()
        {
            using var listener = SpotifySignInListener.Start(0);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var callback = listener.WaitForCodeAsync("expected", timeout.Token);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var response = await client.GetAsync(listener.CallbackUri + "?state=expected&error=access_denied", timeout.Token);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => callback);
            Assert.Equal(AuthenticationConstants.AuthDenied, error.Message);
        }

        [Fact]
        public async Task WaitingForCallbackCanBeCancelled()
        {
            using var listener = SpotifySignInListener.Start(0);
            using var cancellation = new CancellationTokenSource();
            var callback = listener.WaitForCodeAsync("expected", cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => callback);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(65536)]
        public void RejectsInvalidPorts(int port) =>
            Assert.Throws<InvalidOperationException>(() => SpotifySignInListener.Start(port));

        [Theory]
        [InlineData("")]
        [InlineData("-1")]
        [InlineData("65536")]
        [InlineData("1.5")]
        [InlineData("abc")]
        public void SettingsRejectInvalidPortsWithoutSaving(string value)
        {
            var saved = false;
            var model = new SettingsViewModel((_, _, _) => saved = true, () => { }, () => { });
            model.SignInPort = value;
            model.SaveCommand.Execute(null);
            Assert.False(saved);
            Assert.Equal(SettingsConstants.InvalidSignInPort, model.Error);
        }

        [Theory]
        [InlineData("0", 0)]
        [InlineData("5543", 5543)]
        [InlineData("65535", 65535)]
        public void SettingsSaveSelectedPort(string value, int expected)
        {
            int? saved = null;
            var model = new SettingsViewModel((_, _, port) => saved = port, () => { }, () => { });
            model.SignInPort = value;
            model.SaveCommand.Execute(null);
            Assert.Equal(expected, saved);
            Assert.False(model.HasError);
        }
    }
}

using System;
using System.Reflection;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.Services;
using Xunit;

namespace KK.SFPlayer.Tests
{
    internal static class WebPlaybackErrorAssertions
    {
        public static void VerifyOnUiThread()
        {
            RecoverableErrorPreservesConnectedDevice("playback_error", StreamingConstants.PlaybackFailed);
            RecoverableErrorPreservesConnectedDevice("transport_error", StreamingConstants.TransportFailed);
            RecoverableErrorPreservesConnectedDevice("autoplay_failed", StreamingConstants.AutoplayBlocked);
            DisconnectionInvalidatesDeviceAndClearsStalePlayback("not_ready");
            DisconnectionInvalidatesDeviceAndClearsStalePlayback("transport_timeout");
            VolumeFailureDoesNotInterruptTrackOrConnection();
        }

        private static void RecoverableErrorPreservesConnectedDevice(string code, string message)
        {
            using var engine = new WebPlaybackEngine(() => IntPtr.Zero);
            var connection = Task.FromResult("embedded-device");
            SetConnection(engine, connection);
            string? error = null;
            PlaybackProgress? cleared = null;
            engine.PlaybackError += (_, value) => error = value;
            engine.ProgressChanged += (_, value) => cleared = value;

            engine.HandleSdkError(code);

            Assert.Equal(message, error);
            Assert.Same(connection, GetConnection(engine));
            Assert.Null(cleared);
        }

        private static void DisconnectionInvalidatesDeviceAndClearsStalePlayback(string code)
        {
            using var engine = new WebPlaybackEngine(() => IntPtr.Zero);
            SetConnection(engine, Task.FromResult("embedded-device"));
            string? error = null;
            PlaybackProgress? cleared = null;
            bool? playing = null;
            engine.PlaybackError += (_, value) => error = value;
            engine.ProgressChanged += (_, value) => cleared = value;
            engine.PlayingChanged += (_, value) => playing = value;

            engine.HandleSdkError(code);

            Assert.Equal(StreamingConstants.DeviceUnavailable, error);
            Assert.Null(GetConnection(engine));
            Assert.False(playing);
            Assert.NotNull(cleared);
            Assert.Null(cleared.TrackUri);
            Assert.False(cleared.CanSeek);
        }

        private static void VolumeFailureDoesNotInterruptTrackOrConnection()
        {
            using var engine = new WebPlaybackEngine(() => IntPtr.Zero);
            var connection = Task.FromResult("embedded-device");
            SetConnection(engine, connection);
            string? warning = null;
            string? error = null;
            engine.PlaybackWarning += (_, value) => warning = value;
            engine.PlaybackError += (_, value) => error = value;

            engine.HandleSdkError("volume_error");

            Assert.Equal(StreamingConstants.VolumeFailed, warning);
            Assert.Null(error);
            Assert.Same(connection, GetConnection(engine));
        }

        private static object? GetConnection(WebPlaybackEngine engine) =>
            typeof(WebPlaybackEngine).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine);

        private static void SetConnection(WebPlaybackEngine engine, Task<string> connection) =>
            typeof(WebPlaybackEngine).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, connection);
    }
}

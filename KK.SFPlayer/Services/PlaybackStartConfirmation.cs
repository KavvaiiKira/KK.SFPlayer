using System.Diagnostics;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;

namespace KK.SFPlayer.Services
{
    internal sealed class PlaybackStartConfirmation(string? playlistUri, string trackUri)
    {
        private readonly long _requestedAt = Stopwatch.GetTimestamp();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsAccepted { get; set; }

        public Task Ready => _ready.Task;

        public bool Matches(PlaybackProgress progress)
        {
            var maximumPosition = StreamingConstants.StartPositionToleranceMilliseconds + Stopwatch.GetElapsedTime(_requestedAt).TotalMilliseconds;
            return progress.PositionMs <= maximumPosition &&
                (progress.TrackUri == trackUri || progress.OriginalTrackUri == trackUri) &&
                (playlistUri is null || progress.ContextUri == playlistUri);
        }

        public void Observe(PlaybackProgress progress, bool playing)
        {
            if (IsAccepted && playing && Matches(progress))
            {
                _ready.TrySetResult();
            }
        }

        public void Cancel() => _ready.TrySetCanceled();
    }
}

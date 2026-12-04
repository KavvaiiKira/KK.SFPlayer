using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.Services;

namespace KK.SFPlayer.ViewModels
{
    public partial class PlaybackViewModel : ObservableObject, IDisposable
    {
        private readonly IMPlayerService _player;

        private PlaybackProgress _progress = new(0, 0, false, null);

        [ObservableProperty]
        private string? _artworkUrl;

        [ObservableProperty]
        private string _albumName = string.Empty;

        [ObservableProperty]
        private string _trackName = string.Empty;

        [ObservableProperty]
        private string _artistNames = string.Empty;

        [ObservableProperty]
        private string _playlistName = string.Empty;

        private string? _playlistNameUri;

        private string? _seekTrackUri;
        private string? _seekPlaylistUri;
        private string? _startWarning;
        private bool _reportedPlaying;
        private TaskCompletionSource? _playbackReady;
        private PlaybackStartConfirmation? _startConfirmation;
        private CancellationTokenSource? _startCancellation;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLoading))]
        [NotifyPropertyChangedFor(nameof(PlaybackTooltip))]
        private bool _isPreparing;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLoading))]
        [NotifyPropertyChangedFor(nameof(PlaybackTooltip))]
        private bool _isStarting;

        private readonly SemaphoreSlim _modeGate = new(1, 1);

        private PlaybackModes _appliedModes = new(false, 0);

        private PlaybackModes? _pendingModes;

        private DateTime _modeConfirmationDeadline;

        private int _modeRevision;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ElapsedTime))]
        [NotifyPropertyChangedFor(nameof(RemainingTime))]
        private double _positionMs;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SeekMaximum))]
        [NotifyPropertyChangedFor(nameof(RemainingTime))]
        private int _durationMs;

        [ObservableProperty]
        private bool _canSeek;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasNowPlaying))]
        private string _nowPlaying = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PlaybackTooltip))]
        [NotifyPropertyChangedFor(nameof(IsSessionPlaying))]
        private bool _isPlaying;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(TogglePlaybackCommand))]
        [NotifyPropertyChangedFor(nameof(PlaybackTooltip))]
        [NotifyPropertyChangedFor(nameof(IsLoading))]
        private bool _hasPlayback;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(VolumeDescription))]
        private double _volume = StreamingConstants.DefaultVolume * 100;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShuffleTooltip))]
        private bool _shuffleEnabled;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(RepeatTooltip))]
        [NotifyPropertyChangedFor(nameof(IsRepeatEnabled))]
        [NotifyPropertyChangedFor(nameof(IsRepeatOne))]
        private int _repeatMode;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PlaybackTooltip))]
        [NotifyPropertyChangedFor(nameof(IsSessionPlaying))]
        private bool _hasStartedPlayback;

        [ObservableProperty]
        private bool _isChangingMode;

        private readonly Func<Task> _startPlayback;
        private readonly Func<bool> _canStartPlayback;

        internal PlaybackViewModel(
            IMPlayerService player,
            PlayerUiState state,
            Func<Task> startPlayback,
            Func<bool> canStartPlayback)
        {
            _player = player;
            State = state;
            _startPlayback = startPlayback;
            _canStartPlayback = canStartPlayback;
            _player.PreparationChanged += OnPreparationChanged;
            _player.PlayingChanged += OnPlayingChanged;
            _player.ModesChanged += OnModesChanged;
            _player.ProgressChanged += OnProgressChanged;
            _player.PlaybackWarning += OnPlaybackWarning;
            State.PropertyChanged += OnStateChanged;
        }

        public bool HasCurrentTrack => _progress.TrackUri is not null;

        public bool HasNowPlaying => !State.HasStatus && !string.IsNullOrWhiteSpace(NowPlaying);

        public bool IsSeeking { get; private set; }

        public string? CurrentTrackUri => _progress.TrackUri;

        public string? CurrentPlaylistUri => _progress.ContextUri;

        public double SeekMaximum => Math.Max(1, DurationMs);

        public string ElapsedTime => FormatTrackTime(PositionMs);

        public string RemainingTime => string.Format(StreamingConstants.RemainingTimeFormat, FormatTrackTime(DurationMs - PositionMs));

        public string VolumeDescription => string.Format(StreamingConstants.VolumeFormat, Volume);

        public string ShuffleTooltip => ShuffleEnabled ? StreamingConstants.ShuffleOn : StreamingConstants.ShuffleOff;

        public string RepeatTooltip => RepeatMode switch
        {
            1 => StreamingConstants.RepeatAll,
            2 => StreamingConstants.RepeatOne,
            _ => StreamingConstants.RepeatOff,
        };

        public bool IsRepeatEnabled => RepeatMode > 0;

        public bool IsRepeatOne => RepeatMode == 2;

        public bool IsLoading => IsPreparing || IsStarting || (State.IsConnected && State.IsBusy && !HasPlayback);

        public bool CanUseTransport => State.IsConnected && HasStartedPlayback && HasPlayback && !IsStarting;

        public bool IsSessionPlaying => HasStartedPlayback && IsPlaying;

        public bool CanResumePlaylist(string playlistUri) => HasStartedPlayback && HasPlayback && !IsStarting && CurrentPlaylistUri == playlistUri;

        public bool CanChangeModes => CanUseTransport;

        public string PlaybackTooltip => IsLoading ? StreamingConstants.Loading :
            !HasStartedPlayback ? StreamingConstants.Play : IsPlaying ? StreamingConstants.Pause :
            HasPlayback ? StreamingConstants.Resume : StreamingConstants.Play;

        public PlayerUiState State { get; }

        public bool CanTogglePlayback => State.IsConnected && !IsPreparing && !IsStarting &&
            (HasPlayback || (State.CanEdit && _canStartPlayback()));

        internal Task Completion => Task.WhenAll(new[]
        {
            ToggleShuffleCommand.ExecutionTask, CycleRepeatCommand.ExecutionTask,
            NextTrackCommand.ExecutionTask, PreviousTrackCommand.ExecutionTask, TogglePlaybackCommand.ExecutionTask,
        }.OfType<Task>());

        public bool IsCurrentTrack(string uri) => _progress.TrackUri == uri || _progress.OriginalTrackUri == uri;

        public void BeginSeek()
        {
            if (CanSeek)
            {
                IsSeeking = true;
                _seekTrackUri = _progress.TrackUri;
                _seekPlaylistUri = _progress.ContextUri;
            }
        }

        public void CommitSeek()
        {
            if (!IsSeeking)
            {
                return;
            }

            IsSeeking = false;
            if (CanSeek && _seekTrackUri == _progress.TrackUri &&
                (_seekPlaylistUri is null || _progress.ContextUri is null || _seekPlaylistUri == _progress.ContextUri))
            {
                var position = (int)Math.Clamp(PositionMs, 0, DurationMs);
                SendTransport(() => _player.Seek(position));
            }
        }

        public async Task PlayAsync(string? playlistUri, TrackInfo track, int sort, CancellationToken cancellationToken, string? playlistName = null)
        {
            IsSeeking = false;
            _seekTrackUri = null;
            _seekPlaylistUri = null;
            _startWarning = null;
            _playlistNameUri = playlistUri;
            PlaylistName = playlistName ?? string.Empty;
            IsStarting = true;
            _reportedPlaying = false;
            IsPlaying = false;
            _startConfirmation = new PlaybackStartConfirmation(playlistUri, track.Uri);
            OnProgressChanged(this, new PlaybackProgress(0, track.DurationMs, false, track.Uri, playlistUri, track.Name, track.Artists, ArtworkUrl: track.ImageUrl));
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _playbackReady = ready;
            using var start = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _startCancellation = start;
            var entered = false;
            try
            {
                await _modeGate.WaitAsync(start.Token);
                entered = true;
                if (playlistUri is null && _player is ITrackSearchService search)
                {
                    await search.PlayTrackAsync(track, start.Token);
                }
                else
                {
                    await _player.PlayAsync(playlistUri!, track.Position, start.Token, track.Uri, sort);
                }
                if (_pendingModes is not null)
                {
                    _modeConfirmationDeadline = DateTime.UtcNow.AddSeconds(StreamingConstants.ModeConfirmationTimeoutSeconds);
                }
                HasPlayback = true;
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(StreamingConstants.ConnectionTimeoutSeconds), cancellationToken);
                HasStartedPlayback = true;
                State.Status = _startWarning ?? string.Empty;
            }
            catch (OperationCanceledException) when (ready.Task.IsFaulted)
            {
                await ready.Task;
                throw;
            }
            catch (TimeoutException exception)
            {
                throw new InvalidOperationException(StreamingConstants.PlaybackFailed, exception);
            }
            finally
            {
                _playbackReady = null;
                _startCancellation = null;
                _startConfirmation = null;
                if (entered)
                {
                    _modeGate.Release();
                }
                IsStarting = false;
                if (!ready.Task.IsCompletedSuccessfully)
                {
                    HasStartedPlayback = false;
                    HasPlayback = false;
                    IsPlaying = false;
                    OnProgressChanged(this, new PlaybackProgress(0, 0, false, null));
                }
            }
        }

        public void UpdatePlaylistName(PlaylistInfo playlist)
        {
            if (CurrentPlaylistUri == playlist.Uri)
            {
                _playlistNameUri = playlist.Uri;
                PlaylistName = playlist.Name;
            }
        }

        public void RestoreModes(bool shuffle, int repeat)
        {
            RepeatMode = Math.Clamp(repeat, 0, 2);
            ShuffleEnabled = shuffle && RepeatMode == 0;
            _appliedModes = new PlaybackModes(ShuffleEnabled, RepeatMode);
            _pendingModes = _appliedModes;
            _modeConfirmationDeadline = DateTime.MaxValue;
        }

        public void ReportError(string message)
        {
            State.Status = message;
            _playbackReady?.TrySetException(new InvalidOperationException(message));
            _startCancellation?.Cancel();
        }

        public void RefreshCommands()
        {
            UpdateTransportCommands();
            TogglePlaybackCommand.NotifyCanExecuteChanged();
        }

        public void Dispose()
        {
            _playbackReady?.TrySetCanceled();
            _startCancellation?.Cancel();
            _player.PreparationChanged -= OnPreparationChanged;
            _player.PlayingChanged -= OnPlayingChanged;
            _player.ModesChanged -= OnModesChanged;
            _player.ProgressChanged -= OnProgressChanged;
            _player.PlaybackWarning -= OnPlaybackWarning;
            State.PropertyChanged -= OnStateChanged;
            _ = DisposeGateAsync();
        }

        private void OnPlaybackWarning(object? sender, string message)
        {
            if (IsStarting)
            {
                _startWarning = message;
            }
            else
            {
                State.Status = message;
            }
        }

        private static string FormatTrackTime(double milliseconds)
        {
            var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
            return $"{(int)time.TotalMinutes}:{time.Seconds:00}";
        }

        private void OnProgressChanged(object? sender, PlaybackProgress progress)
        {
            if (IsStarting && _startConfirmation is { } confirmation && !confirmation.Matches(progress))
            {
                return;
            }

            IsPlaying = progress.TrackUri is not null && _reportedPlaying;
            if (IsStarting && IsPlaying)
            {
                _playbackReady?.TrySetResult();
            }

            if (IsSeeking && (_seekTrackUri != progress.TrackUri ||
                (_seekPlaylistUri is not null && progress.ContextUri is not null && _seekPlaylistUri != progress.ContextUri)))
            {
                IsSeeking = false;
            }

            var trackChanged = _progress.TrackUri != progress.TrackUri || _progress.OriginalTrackUri != progress.OriginalTrackUri;
            var playlistChanged = _progress.ContextUri != progress.ContextUri;
            _progress = progress;
            if (_playlistNameUri != progress.ContextUri)
            {
                _playlistNameUri = null;
                PlaylistName = string.Empty;
            }
            if (!IsStarting)
            {
                HasPlayback = progress.TrackUri is not null;
            }
            ArtworkUrl = progress.ArtworkUrl;
            AlbumName = progress.AlbumName ?? string.Empty;
            TrackName = progress.TrackName ?? string.Empty;
            ArtistNames = progress.Artists ?? string.Empty;
            OnPropertyChanged(nameof(HasCurrentTrack));
            NowPlaying = string.IsNullOrWhiteSpace(progress.TrackName) ? string.Empty :
                string.IsNullOrWhiteSpace(progress.Artists) ? progress.TrackName : $"{progress.TrackName} - {progress.Artists}";
            if (trackChanged)
            {
                OnPropertyChanged(nameof(CurrentTrackUri));
            }

            if (playlistChanged)
            {
                OnPropertyChanged(nameof(CurrentPlaylistUri));
            }
            DurationMs = Math.Max(0, progress.DurationMs);
            CanSeek = progress.CanSeek && DurationMs > 0;
            if (!IsSeeking)
            {
                PositionMs = Math.Clamp(progress.PositionMs, 0, DurationMs);
            }
        }

        partial void OnHasPlaybackChanged(bool value) => UpdateTransportCommands();

        partial void OnIsStartingChanged(bool value) => RefreshCommands();

        partial void OnHasStartedPlaybackChanged(bool value) => RefreshCommands();

        partial void OnIsPreparingChanged(bool value) => RefreshCommands();

        private void UpdateTransportCommands()
        {
            PreviousTrackCommand.NotifyCanExecuteChanged();
            NextTrackCommand.NotifyCanExecuteChanged();
            ToggleShuffleCommand.NotifyCanExecuteChanged();
            CycleRepeatCommand.NotifyCanExecuteChanged();
        }

        private void OnModesChanged(object? sender, PlaybackModes modes)
        {
            if (_pendingModes is { } pending && (IsChangingMode || DateTime.UtcNow < _modeConfirmationDeadline))
            {
                if (modes == pending && !IsChangingMode)
                {
                    _appliedModes = modes;
                    _pendingModes = null;
                }

                return;
            }

            _pendingModes = null;
            _appliedModes = modes;
            ShuffleEnabled = modes.Shuffle;
            RepeatMode = modes.RepeatMode;
        }

        [RelayCommand(CanExecute = nameof(CanUseTransport))]
        private Task PreviousTrackAsync() => SendTransportAsync(_player.PreviousTrackAsync);

        [RelayCommand(CanExecute = nameof(CanUseTransport))]
        private Task NextTrackAsync() => SendTransportAsync(_player.NextTrackAsync);

        private async Task SendTransportAsync(Func<CancellationToken, Task> action)
        {
            try
            {
                await action(State.CancellationToken);
            }
            catch (OperationCanceledException) when (State.CancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                State.Status = ErrorMessages.From(exception);
            }
        }

        private void SendTransport(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                State.Status = ErrorMessages.From(exception);
            }
        }

        [RelayCommand(CanExecute = nameof(CanChangeModes), AllowConcurrentExecutions = true)]
        private Task ToggleShuffleAsync()
        {
            var enabled = !ShuffleEnabled;
            return ChangeModeAsync(new PlaybackModes(enabled, enabled ? 0 : RepeatMode));
        }

        [RelayCommand(CanExecute = nameof(CanChangeModes), AllowConcurrentExecutions = true)]
        private Task CycleRepeatAsync()
        {
            var mode = (RepeatMode + 1) % 3;
            return ChangeModeAsync(new PlaybackModes(mode == 0 && ShuffleEnabled, mode));
        }

        private async Task ChangeModeAsync(PlaybackModes requested)
        {
            var revision = ++_modeRevision;
            var cancellationToken = State.CancellationToken;
            _pendingModes = requested;
            _modeConfirmationDeadline = DateTime.MaxValue;
            ShuffleEnabled = requested.Shuffle;
            RepeatMode = requested.RepeatMode;
            var entered = false;
            try
            {
                await _modeGate.WaitAsync(cancellationToken);
                entered = true;
                IsChangingMode = true;
                if (requested.Shuffle)
                {
                    if (_appliedModes.RepeatMode != 0)
                    {
                        await _player.SetRepeatAsync(0, cancellationToken);
                        _appliedModes = _appliedModes with { RepeatMode = 0 };
                    }

                    await _player.SetShuffleAsync(true, cancellationToken);
                }
                else
                {
                    if (_appliedModes.Shuffle)
                    {
                        await _player.SetShuffleAsync(false, cancellationToken);
                        _appliedModes = _appliedModes with { Shuffle = false };
                    }

                    await _player.SetRepeatAsync(requested.RepeatMode, cancellationToken);
                }

                _appliedModes = requested;
                if (revision == _modeRevision)
                {
                    _modeConfirmationDeadline = DateTime.UtcNow.AddSeconds(StreamingConstants.ModeConfirmationTimeoutSeconds);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (revision == _modeRevision)
                {
                    _pendingModes = null;
                    ShuffleEnabled = _appliedModes.Shuffle;
                    RepeatMode = _appliedModes.RepeatMode;
                }

                State.Status = ErrorMessages.From(exception);
            }
            finally
            {
                if (entered)
                {
                    IsChangingMode = false;
                    _modeGate.Release();
                }
            }
        }

        partial void OnVolumeChanged(double value)
        {
            var normalized = double.IsFinite(value) ?
                Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 100) : StreamingConstants.DefaultVolume * 100;
            if (value != normalized)
            {
                Volume = normalized;
                return;
            }
            try
            {
                _player.SetVolume(value / 100);
            }
            catch (Exception exception)
            {
                State.Status = ErrorMessages.From(exception);
            }
        }

        private void OnPreparationChanged(object? sender, bool preparing) => IsPreparing = preparing;

        private void OnPlayingChanged(object? sender, bool playing)
        {
            _reportedPlaying = playing;
            if (!IsStarting)
            {
                IsPlaying = playing;
                HasPlayback = playing || _progress.TrackUri is not null;
            }
        }

        private async Task DisposeGateAsync()
        {
            await Completion.ConfigureAwait(false);
            _modeGate.Dispose();
        }

        private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            RefreshCommands();
            OnPropertyChanged(nameof(HasNowPlaying));
            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(PlaybackTooltip));
            if (e.PropertyName == nameof(PlayerUiState.IsConnected) && !State.IsConnected)
            {
                _playbackReady?.TrySetException(new InvalidOperationException(AuthenticationConstants.NotConnected));
                _startCancellation?.Cancel();
                _startConfirmation = null;
                IsPreparing = false;
                _pendingModes = null;
                _appliedModes = new PlaybackModes(false, 0);
                _modeRevision++;
                HasStartedPlayback = false;
                HasPlayback = false;
                IsPlaying = false;
                ShuffleEnabled = false;
                RepeatMode = 0;
                IsSeeking = false;
                OnProgressChanged(this, new PlaybackProgress(0, 0, false, null));
            }
        }

        [RelayCommand(CanExecute = nameof(CanTogglePlayback))]
        private async Task TogglePlaybackAsync()
        {
            if (!HasPlayback || !HasStartedPlayback)
            {
                await _startPlayback();
                return;
            }

            SendTransport(() => _player.SetPaused(IsPlaying));
        }
    }
}

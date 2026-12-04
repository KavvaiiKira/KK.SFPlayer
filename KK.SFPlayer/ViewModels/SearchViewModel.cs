using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    public partial class SearchViewModel : ObservableObject, IDisposable
    {
        private readonly ITrackSearchService? _search;
        private readonly PlayerUiState _state;
        private readonly LibraryViewModel _library;
        private readonly PlaylistMembershipService? _membership;
        private readonly List<Task> _pending = [];
        private CancellationTokenSource? _queryRequest;
        private CancellationTokenSource? _membershipRequest;
        private Task _membershipTask = Task.CompletedTask;
        private int _nextOffset;
        private bool _hasMore;
        private bool _disposed;
        private CancellationTokenSource _session = new();
        private CancellationTokenSource? _artworkLifetime = new();
        private string? _loadedQuery;

        [ObservableProperty]
        private bool _isOpen;

        [ObservableProperty]
        private bool _isPickerOpen;

        [ObservableProperty]
        private string _query = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowResults))]
        private bool _isSearching;

        [ObservableProperty]
        private bool _isAdding;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasStatus))]
        private string _status = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasMembershipStatus))]
        private string _membershipStatus = string.Empty;

        internal SearchViewModel(IMPlayerService player, PlayerUiState state, PlaybackViewModel playback, LibraryViewModel library)
        {
            _search = player as ITrackSearchService;
            _state = state;
            _library = library;
            Playback = playback;
            if (_search is not null)
            {
                _membership = new PlaylistMembershipService(_search);
                _membership.Changed += OnMembershipChanged;
            }
            Playback.PropertyChanged += OnPlaybackChanged;
            _state.PropertyChanged += OnStateChanged;
        }

        public ObservableCollection<SearchTrackViewModel> Results { get; } = [];

        public ObservableCollection<PlaylistInfo> WritablePlaylists { get; } = [];

        public PlaybackViewModel Playback { get; }

        public bool HasStatus => !string.IsNullOrEmpty(Status);

        public bool HasMembershipStatus => !string.IsNullOrEmpty(MembershipStatus);

        public bool ShowResults => !string.IsNullOrWhiteSpace(Query);

        public bool CanPlay => _state.CanUsePlayer && !Playback.IsStarting;

        public bool CanAddCurrentTrack => Playback.HasCurrentTrack && Playback.CurrentPlaylistUri is null &&
            _state.IsConnected && _membership?.IsReady == true && !_membership.IsChecking && _membership.Find(Playback.CurrentTrackUri).Count == 0;

        public bool HasNoWritablePlaylists => WritablePlaylists.Count == 0;

        internal Task Completion => Task.WhenAll(_pending.Concat(new[] { PlayResultCommand.ExecutionTask, AddToPlaylistCommand.ExecutionTask }.OfType<Task>()));

        public void Open()
        {
            if (_disposed || _search is null || !_state.CanUsePlayer || IsOpen)
            {
                return;
            }
            IsPickerOpen = false;
            IsOpen = true;
            StartMembershipRefresh();
            if (!string.IsNullOrWhiteSpace(Query))
            {
                if (_loadedQuery == Query.Trim())
                {
                    _queryRequest = CancellationTokenSource.CreateLinkedTokenSource(_state.CancellationToken);
                }
                else
                {
                    QueueSearch();
                }
            }
        }

        public void Close()
        {
            IsOpen = false;
            IsPickerOpen = false;
            CancelQuery();
        }

        public void Reset()
        {
            Close();
            ClearResults();
            _membershipRequest?.Cancel();
            _membershipRequest?.Dispose();
            _membershipRequest = null;
            _membership?.Clear();
            _session.Cancel();
            _session.Dispose();
            _session = new CancellationTokenSource();
            Query = string.Empty;
            WritablePlaylists.Clear();
        }

        public void Dispose()
        {
            _disposed = true;
            _session.Cancel();
            _session.Dispose();
            Close();
            ClearResults();
            _membershipRequest?.Cancel();
            _membershipRequest?.Dispose();
            _membershipRequest = null;
            Playback.PropertyChanged -= OnPlaybackChanged;
            _state.PropertyChanged -= OnStateChanged;
            if (_membership is not null)
            {
                _membership.Changed -= OnMembershipChanged;
            }
        }

        public async Task LoadMoreAsync()
        {
            if (!IsOpen || IsSearching || !_hasMore || _queryRequest is not { } request)
            {
                return;
            }
            var task = LoadPageAsync(Query.Trim(), _nextOffset, request.Token);
            TrackTask(task);
            await task;
        }

        [RelayCommand]
        private void ClearAndClose()
        {
            Close();
            Query = string.Empty;
        }

        [RelayCommand]
        private void OpenPicker()
        {
            if (!CanAddCurrentTrack)
            {
                return;
            }
            Close();
            Status = string.Empty;
            IsPickerOpen = true;
        }

        [RelayCommand(CanExecute = nameof(CanPlay))]
        private async Task PlayResultAsync(SearchTrackViewModel? result)
        {
            if (result is null)
            {
                return;
            }
            Status = string.Empty;
            await _state.RunAsync(async token =>
            {
                if (_membership?.IsChecking == true || _membership?.Find(result.Track.Uri).Count == 0)
                {
                    await _membershipTask.WaitAsync(token);
                }
                var matches = _membership?.Find(result.Track.Uri) ?? [];
                var match = matches.FirstOrDefault(item => item.Playlist.Uri == Playback.CurrentPlaylistUri) ?? matches.FirstOrDefault();
                await Playback.PlayAsync(match?.Playlist.Uri, result.Track with { Position = match?.Track.Position ?? 0 },
                    match is null ? 0 : _library.GetSort(match.Playlist.Id), token, match?.Playlist.Name);
            });
            if (IsOpen)
            {
                Status = _state.Status;
            }
        }

        [RelayCommand]
        private async Task AddToPlaylistAsync(PlaylistInfo? playlist)
        {
            if (playlist is null || _search is null || IsAdding || Playback.CurrentTrackUri is not { } uri)
            {
                return;
            }
            IsAdding = true;
            Status = string.Empty;
            try
            {
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(_state.CancellationToken, _session.Token);
                await _search.AddTrackAsync(playlist, uri, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                IsPickerOpen = false;
                StartMembershipRefresh();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await ReportFailureAsync(exception);
            }
            finally
            {
                IsAdding = false;
            }
        }

        partial void OnQueryChanged(string value)
        {
            OnPropertyChanged(nameof(ShowResults));
            QueueSearch();
        }

        private void CancelQuery()
        {
            var request = _queryRequest;
            _queryRequest = null;
            request?.Cancel();
            request?.Dispose();
            IsSearching = false;
        }

        private void ClearResults()
        {
            _loadedQuery = null;
            _artworkLifetime?.Cancel();
            foreach (var result in Results)
            {
                result.Dispose();
            }
            Results.Clear();
            _artworkLifetime?.Dispose();
            _artworkLifetime = _disposed ? null : CancellationTokenSource.CreateLinkedTokenSource(_state.CancellationToken);
        }

        private void QueueSearch()
        {
            CancelQuery();
            ClearResults();
            _loadedQuery = null;
            Status = string.Empty;
            _nextOffset = 0;
            _hasMore = false;
            if (_disposed || !IsOpen || string.IsNullOrWhiteSpace(Query) || _search is null)
            {
                IsSearching = false;
                return;
            }
            var request = CancellationTokenSource.CreateLinkedTokenSource(_state.CancellationToken);
            _queryRequest = request;
            TrackTask(SearchAfterDelayAsync(Query.Trim(), request));
        }

        private async Task SearchAfterDelayAsync(string query, CancellationTokenSource request)
        {
            var token = request.Token;
            try
            {
                await Task.Delay(SearchConstants.DebounceMilliseconds, token);
                token.ThrowIfCancellationRequested();
                await LoadPageAsync(query, 0, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private async Task LoadPageAsync(string query, int offset, CancellationToken token)
        {
            IsSearching = true;
            Status = string.Empty;
            try
            {
                var page = await _search!.SearchTracksAsync(query, offset, token);
                token.ThrowIfCancellationRequested();
                foreach (var track in page.Tracks)
                {
                    if (!Results.Any(item => item.Track.Uri == track.Uri))
                    {
                        Results.Add(new SearchTrackViewModel(track, _artworkLifetime!.Token));
                    }
                }
                _loadedQuery = query;
                _nextOffset = page.NextOffset;
                _hasMore = page.HasMore;
                UpdateResults();
                Status = Results.Count == 0 ? SearchConstants.NoResults : string.Empty;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (!token.IsCancellationRequested)
                {
                    await ReportFailureAsync(exception);
                }
            }
            finally
            {
                if (_queryRequest?.Token == token)
                {
                    IsSearching = false;
                }
            }
        }

        private void StartMembershipRefresh()
        {
            if (_membership is null || _membership.IsChecking)
            {
                return;
            }
            _membershipRequest?.Dispose();
            var request = CancellationTokenSource.CreateLinkedTokenSource(_state.CancellationToken);
            _membershipRequest = request;
            _membershipTask = RefreshMembershipAsync(request);
            TrackTask(_membershipTask);
        }

        private async Task RefreshMembershipAsync(CancellationTokenSource request)
        {
            try
            {
                await _membership!.RefreshAsync(request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (!_disposed && !request.IsCancellationRequested)
                {
                    await ReportFailureAsync(exception, true);
                }
            }
        }

        private void UpdateResults()
        {
            foreach (var result in Results)
            {
                var matches = _membership?.Find(result.Track.Uri) ?? [];
                result.HasPlaylist = matches.Count > 0;
                result.PlaylistName = matches.FirstOrDefault()?.Playlist.Name ?? string.Empty;
                result.IsCurrent = Playback.IsCurrentTrack(result.Track.Uri);
                result.IsPlaying = result.IsCurrent && Playback.IsPlaying;
            }
            OnPropertyChanged(nameof(CanAddCurrentTrack));
        }

        private void OnMembershipChanged(object? sender, EventArgs e)
        {
            if (_disposed)
            {
                return;
            }
            MembershipStatus = _membership?.IsChecking == true ?
                (_membership.Playlists.Count > 0 ? string.Empty : SearchConstants.Checking) :
                _membership?.IsComplete == true ? string.Empty : SearchConstants.Incomplete;
            WritablePlaylists.Clear();
            foreach (var playlist in _membership?.Playlists.Where(item => item.CanEdit) ?? [])
            {
                WritablePlaylists.Add(playlist);
            }
            OnPropertyChanged(nameof(HasNoWritablePlaylists));
            UpdateResults();
        }

        private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlaybackViewModel.CurrentTrackUri) or nameof(PlaybackViewModel.CurrentPlaylistUri) or nameof(PlaybackViewModel.IsPlaying))
            {
                if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrackUri))
                {
                    IsPickerOpen = false;
                }
                UpdateResults();
            }
            PlayResultCommand.NotifyCanExecuteChanged();
        }

        private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PlayerUiState.IsConnected) && !_state.IsConnected)
            {
                Reset();
            }
            else if (e.PropertyName == nameof(PlayerUiState.IsBlocked) && _state.IsBlocked)
            {
                Close();
            }
            PlayResultCommand.NotifyCanExecuteChanged();
        }

        private async Task ReportFailureAsync(Exception exception, bool membership = false)
        {
            if (membership)
            {
                MembershipStatus = ErrorMessages.From(exception);
            }
            else
            {
                Status = ErrorMessages.From(exception);
            }
            if (ErrorMessages.IsAuthenticationFailure(exception))
            {
                await _state.RunAsync(_ => Task.FromException(exception));
            }
        }

        private void TrackTask(Task task)
        {
            _pending.RemoveAll(item => item.IsCompleted);
            _pending.Add(task);
        }
    }
}

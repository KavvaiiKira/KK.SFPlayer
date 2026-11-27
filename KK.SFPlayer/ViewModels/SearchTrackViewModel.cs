using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using KK.SFPlayer.Models.Records;
using KK.SFPlayer.Services;

namespace KK.SFPlayer.ViewModels
{
    public partial class SearchTrackViewModel : ObservableObject, IDisposable
    {
        private readonly CancellationToken _lifetime;
        private bool _artworkRequested;
        private bool _disposed;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasArtwork))]
        private Bitmap? _artwork;

        [ObservableProperty]
        private bool _isCurrent;

        [ObservableProperty]
        private bool _isPlaying;

        [ObservableProperty]
        private bool _hasPlaylist;

        [ObservableProperty]
        private string _playlistName = string.Empty;

        public SearchTrackViewModel(TrackInfo track) : this(track, CancellationToken.None)
        {
        }

        internal SearchTrackViewModel(TrackInfo track, CancellationToken lifetime)
        {
            Track = track;
            _lifetime = lifetime;
        }

        public TrackInfo Track { get; }

        public bool HasArtwork => Artwork is not null;

        public void Dispose()
        {
            _disposed = true;
            var previous = Artwork;
            Artwork = null;
            previous?.Dispose();
        }

        internal void EnsureArtwork()
        {
            if (_disposed || _artworkRequested || string.IsNullOrEmpty(Track.ImageUrl))
            {
                return;
            }
            _artworkRequested = true;
            _ = LoadArtworkAsync();
        }

        private async Task LoadArtworkAsync()
        {
            try
            {
                var bitmap = await SearchArtworkLoader.LoadAsync(Track.ImageUrl!, _lifetime);
                if (_disposed || _lifetime.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }
                Artwork = bitmap;
            }
            catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException or
                ArgumentException or InvalidOperationException or NotSupportedException)
            {
                _artworkRequested = false;
            }
        }
    }
}

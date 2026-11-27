using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Models.Records;

namespace KK.SFPlayer.Services
{
    internal interface ITrackSearchService
    {
        Task<SearchPage> SearchTracksAsync(string query, int offset, CancellationToken cancellationToken);

        Task<IReadOnlyList<PlaylistInfo>> GetSearchPlaylistsAsync(CancellationToken cancellationToken);

        Task<IReadOnlyList<TrackInfo>> GetSearchPlaylistTracksAsync(PlaylistInfo playlist, CancellationToken cancellationToken);

        Task PlayTrackAsync(TrackInfo track, CancellationToken cancellationToken);

        Task AddTrackAsync(PlaylistInfo playlist, string trackUri, CancellationToken cancellationToken);
    }
}

using System.Collections.Generic;

namespace KK.SFPlayer.Models.Records
{
    public sealed record SearchPage(IReadOnlyList<TrackInfo> Tracks, int NextOffset, bool HasMore);
}

using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace KK.SFPlayer.Services
{
    internal static class SearchArtworkLoader
    {
        private static readonly HttpClient Client = new(new TransientRetryHandler()) { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Downloads = new(4, 4);

        public static async Task<Bitmap> LoadAsync(string url, CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new ArgumentException(nameof(url));
            }
            await Downloads.WaitAsync(cancellationToken);
            try
            {
                var bytes = await Client.GetByteArrayAsync(uri, cancellationToken);
                return await Task.Run(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(stream, 64);
                }, cancellationToken);
            }
            finally
            {
                Downloads.Release();
            }
        }
    }
}

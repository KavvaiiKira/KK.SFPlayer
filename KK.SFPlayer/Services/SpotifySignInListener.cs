using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using KK.SFPlayer.Constants;

namespace KK.SFPlayer.Services
{
    internal sealed class SpotifySignInListener : IDisposable
    {
        private readonly TcpListener _listener;

        private SpotifySignInListener(TcpListener listener)
        {
            _listener = listener;
            CallbackUri = new UriBuilder(AuthenticationConstants.RedirectUri)
            {
                Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            }.Uri;
        }

        public Uri CallbackUri { get; }

        public static SpotifySignInListener Start(int port)
        {
            if (port < 0 || port > AuthenticationConstants.MaximumPort)
            {
                throw new InvalidOperationException(SettingsConstants.InvalidSignInPort);
            }

            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start();
                return new SpotifySignInListener(listener);
            }
            catch (SocketException exception)
            {
                listener.Stop();
                throw new InvalidOperationException(AuthenticationConstants.AuthListenerFailed, exception);
            }
        }

        public async Task<string> WaitForCodeAsync(string state, CancellationToken cancellationToken)
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(AuthenticationConstants.CallbackReadTimeoutSeconds));
                using var stream = client.GetStream();
                try
                {
                    var uri = await ReadRequestAsync(stream, timeout.Token);
                    var query = uri is null ? null : HttpUtility.ParseQueryString(uri.Query);
                    if (uri?.AbsolutePath != CallbackUri.AbsolutePath || query?["state"] != state)
                    {
                        await RespondAsync(stream, 400, AuthenticationConstants.AuthCallbackFailed, timeout.Token);
                        continue;
                    }

                    var code = query["code"];
                    var success = query["error"] is null && !string.IsNullOrWhiteSpace(code);
                    await RespondAsync(stream, 200,
                        success ? AuthenticationConstants.AuthCallbackSuccess : AuthenticationConstants.AuthCallbackFailed,
                        timeout.Token);
                    if (!success)
                    {
                        throw new InvalidOperationException(AuthenticationConstants.AuthDenied);
                    }

                    return code!;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
                catch (IOException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }

        public void Dispose() => _listener.Stop();

        private async Task<Uri?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            var buffer = new byte[AuthenticationConstants.MaximumCallbackRequestBytes];
            var length = 0;
            while (length < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
                if (read == 0)
                {
                    return null;
                }

                length += read;
                var text = Encoding.ASCII.GetString(buffer, 0, length);
                if (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    continue;
                }

                var line = text[..text.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ');
                return line.Length == 3 && line[0] == "GET" &&
                    line[1].StartsWith('/') && !line[1].StartsWith("//", StringComparison.Ordinal) &&
                    Uri.TryCreate(CallbackUri, line[1], out var uri) &&
                    uri.Host == CallbackUri.Host && uri.Port == CallbackUri.Port ? uri : null;
            }

            return null;
        }

        private static async Task RespondAsync(NetworkStream stream, int status, string message, CancellationToken cancellationToken)
        {
            var body = Encoding.UTF8.GetBytes(message);
            var reason = status == 200 ? "OK" : "Bad Request";
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, cancellationToken);
            await stream.WriteAsync(body, cancellationToken);
        }
    }
}

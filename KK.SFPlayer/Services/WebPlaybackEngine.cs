using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using KK.SFPlayer.Constants;
using Microsoft.Web.WebView2.Core;
using KK.SFPlayer.Models.Records;

namespace KK.SFPlayer.Services
{
    internal sealed class WebPlaybackEngine : ILocalPlaybackEngine
    {
        private readonly Func<IntPtr> _getWindowHandle;
        private readonly string _profileDirectory;
        private CoreWebView2Controller? _controller;
        private CoreWebView2Environment? _environment;
        private readonly DispatcherTimer _brandingTimer = new() { Interval = TimeSpan.FromSeconds(AudioSessionConstants.RefreshIntervalSeconds) };
        private bool _isBranding;
        private AudioSessionBrandingMonitor? _brandingMonitor;
        private bool _resetRequired;
        private bool _isDeviceReady;
        private CancellationTokenSource? _session;
        private Task<string>? _connection;
        private Task? _initialization;
        private TaskCompletionSource? _pageReady;
        private TaskCompletionSource<string>? _ready;
        private Func<CancellationToken, Task<string>>? _getAccessToken;
        private bool _disposed;
        private double _volume = StreamingConstants.DefaultVolume;
        private readonly Dictionary<int, TaskCompletionSource> _startBarriers = [];
        private int _barrierId;
        private string? _trackUri;

        public WebPlaybackEngine(Func<IntPtr> getWindowHandle, string? profileDirectory = null)
        {
            _getWindowHandle = getWindowHandle;
            _brandingTimer.Tick += OnBrandingTick;
            _profileDirectory = profileDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ApplicationConstants.AppName,
                StreamingConstants.ProfileDirectory);
        }

        public event EventHandler<string>? PlaybackError;

        public event EventHandler<string>? PlaybackWarning;

        public event EventHandler<bool>? PlayingChanged;

        public event EventHandler<PlaybackModes>? ModesChanged;

        public event EventHandler<PlaybackProgress>? ProgressChanged;

        public IReadOnlySet<int> GetPlaybackProcessIds()
        {
            try
            {
                return _environment?.GetProcessInfos().Select(process => process.ProcessId).Append(Environment.ProcessId).ToHashSet() ?? [];
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException)
            {
                return new HashSet<int>();
            }
        }

        public void Seek(int positionMs)
        {
            if (_controller is null || _connection?.IsCompletedSuccessfully != true)
            {
                throw new InvalidOperationException(StreamingConstants.DeviceUnavailable);
            }

            _controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "seek", position = Math.Max(0, positionMs), trackUri = _trackUri }));
        }

        public void NextTrack() => SendTransportCommand("next");

        public void PreviousTrack() => SendTransportCommand("previous");

        public void SetPaused(bool paused) => SendTransportCommand(paused ? "pause" : "resume");

        public void RefreshState(string? trackUri = null)
        {
            if (_controller is not null)
            {
                _controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "refresh", trackUri }));
            }
        }

        public void SetVolume(double volume)
        {
            _volume = Math.Clamp(volume, 0, 1);
            _controller?.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "volume", volume = _volume }));
        }

        public async Task PrepareStartAsync(CancellationToken cancellationToken)
        {
            if (_controller is null || _connection?.IsCompletedSuccessfully != true)
            {
                throw new InvalidOperationException(StreamingConstants.DeviceUnavailable);
            }
            var id = ++_barrierId;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _startBarriers[id] = ready;
            try
            {
                _controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "prepare", id }));
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(StreamingConstants.ConnectionTimeoutSeconds), cancellationToken);
            }
            catch (TimeoutException)
            {
                ResetCore();
                throw new InvalidOperationException(StreamingConstants.DeviceUnavailable);
            }
            finally
            {
                _startBarriers.Remove(id);
            }
        }

        public async Task<string> GetDeviceAsync(
            Func<CancellationToken, Task<string>> getAccessToken,
            CancellationToken cancellationToken)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => GetDeviceAsync(getAccessToken, cancellationToken));
            }

            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
            {
                throw new InvalidOperationException(StreamingConstants.Unsupported);
            }

            if (_connection is null || _connection.IsFaulted || _connection.IsCanceled)
            {
                if (_connection is not null || _resetRequired)
                {
                    ResetCore();
                }

                _getAccessToken = getAccessToken;
                _ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                _connection = ConnectAsync(_ready, cancellationToken);
            }

            return await _connection.WaitAsync(cancellationToken);
        }

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync(() => InitializeAsync(cancellationToken));
                return;
            }

            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
            {
                throw new InvalidOperationException(StreamingConstants.Unsupported);
            }

            if (_initialization is null || _initialization.IsFaulted || _initialization.IsCanceled)
            {
                _session?.Cancel();
                _session?.Dispose();
                _session = new CancellationTokenSource();
                _pageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _initialization = CreateBrowserAsync(_pageReady, _session.Token);
            }

            await _initialization.WaitAsync(cancellationToken);
        }

        public void Reset()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(ResetCore);
                return;
            }

            ResetCore();
        }

        public void Dispose()
        {
            _disposed = true;
            Reset();
        }

        internal void HandleSdkError(string? code)
        {
            if (code == "volume_error")
            {
                PlaybackWarning?.Invoke(this, StreamingConstants.VolumeFailed);
                return;
            }
            var message = code switch
            {
                "authentication_error" => StreamingConstants.Reauthorize,
                "account_error" => StreamingConstants.PremiumRequired,
                "playback_error" => StreamingConstants.PlaybackFailed,
                "transport_error" => StreamingConstants.TransportFailed,
                "autoplay_failed" => StreamingConstants.AutoplayBlocked,
                "not_ready" or "transport_timeout" => StreamingConstants.DeviceUnavailable,
                _ => StreamingConstants.InitializationFailed,
            };
            if (code is "playback_error" or "transport_error" or "autoplay_failed")
            {
                if (_ready?.TrySetException(new InvalidOperationException(message)) != true)
                {
                    PlaybackError?.Invoke(this, message);
                }
                return;
            }
            Fail(message);
        }

        private async void OnBrandingTick(object? sender, EventArgs e)
        {
            var session = _session;
            if (_isBranding || _environment is null || session is null || session.IsCancellationRequested)
            {
                return;
            }

            _isBranding = true;
            try
            {
                var processIds = GetPlaybackProcessIds();
                var cancellationToken = session.Token;
                var monitor = _brandingMonitor;
                await Task.Run(() =>
                {
                    monitor?.RefreshDevices();
                    AudioSessionBranding.Apply(processIds, ApplicationConstants.AppName, AudioSessionBranding.IconLocation, cancellationToken);
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException)
            {
            }
            finally
            {
                _isBranding = false;
            }
        }

        private void SendTransportCommand(string command)
        {
            if (_controller is null || _connection?.IsCompletedSuccessfully != true)
            {
                throw new InvalidOperationException(StreamingConstants.DeviceUnavailable);
            }

            _controller.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = command }));
        }

        private async Task<string> ConnectAsync(TaskCompletionSource<string> ready, CancellationToken cancellationToken)
        {
            await InitializeAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_session!.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(StreamingConstants.ConnectionTimeoutSeconds));
            _controller!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "connect",
                name = ApplicationConstants.AppName,
                volume = _volume,
            }));
            return await ready.Task.WaitAsync(timeout.Token);
        }

        private async Task CreateBrowserAsync(TaskCompletionSource ready, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(StreamingConstants.ConnectionTimeoutSeconds));
            CoreWebView2Controller? controller = null;
            var attached = false;
            try
            {
                var handle = _getWindowHandle();
                if (handle == IntPtr.Zero)
                {
                    throw new InvalidOperationException(StreamingConstants.InitializationFailed);
                }

                var environment = await CoreWebView2Environment.CreateAsync(
                    null,
                    _profileDirectory,
                    new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
                _environment = environment;
                timeout.Token.ThrowIfCancellationRequested();
                controller = await environment.CreateCoreWebView2ControllerAsync(handle);
                timeout.Token.ThrowIfCancellationRequested();
                _controller = controller;
                attached = true;
                controller.Bounds = new Rectangle(0, 0, 1, 1);
                controller.IsVisible = true;
                var browser = controller.CoreWebView2;
                var brandingMonitor = new AudioSessionBrandingMonitor((int)browser.BrowserProcessId);
                _brandingMonitor = brandingMonitor;
                await Task.Run(brandingMonitor.RefreshDevices, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                browser.Settings.AreDevToolsEnabled = false;
                browser.Settings.AreDefaultContextMenusEnabled = false;
                browser.Settings.AreHostObjectsAllowed = false;
                browser.Settings.IsStatusBarEnabled = false;
                browser.Settings.IsWebMessageEnabled = true;
                browser.NavigationStarting += (_, args) => args.Cancel = args.Uri != StreamingConstants.Page;
                browser.NewWindowRequested += (_, args) => args.Handled = true;
                browser.PermissionRequested += (_, args) =>
                {
                    if (args.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera)
                    {
                        args.State = CoreWebView2PermissionState.Deny;
                        args.Handled = true;
                    }
                };
                browser.WebMessageReceived += OnWebMessageReceived;
                browser.IsDocumentPlayingAudioChanged += (sender, _) => OnBrandingTick(sender, EventArgs.Empty);
                _brandingTimer.Start();
                browser.ProcessFailed += (sender, _) =>
                {
                    if (ReferenceEquals(sender, _controller?.CoreWebView2))
                    {
                        Fail(StreamingConstants.InitializationFailed);
                    }
                };
                browser.NavigationCompleted += (sender, args) =>
                {
                    if (ReferenceEquals(sender, _controller?.CoreWebView2) && !args.IsSuccess)
                    {
                        Fail(StreamingConstants.InitializationFailed);
                    }
                };
                browser.SetVirtualHostNameToFolderMapping(
                    StreamingConstants.Host,
                    Path.Combine(AppContext.BaseDirectory, "Assets", "Playback"),
                    CoreWebView2HostResourceAccessKind.DenyCors);
                browser.Navigate(StreamingConstants.Page);
                await ready.Task.WaitAsync(timeout.Token);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                throw new InvalidOperationException(StreamingConstants.RuntimeMissing);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException(StreamingConstants.InitializationFailed);
            }
            finally
            {
                if (!ready.Task.IsCompletedSuccessfully || cancellationToken.IsCancellationRequested)
                {
                    if (ReferenceEquals(_pageReady, ready))
                    {
                        _brandingTimer.Stop();
                        _brandingMonitor?.Dispose();
                        _brandingMonitor = null;
                        _environment = null;
                    }

                    if (controller is not null && (!attached || ReferenceEquals(_controller, controller)))
                    {
                        controller.Close();
                    }

                    if (ReferenceEquals(_controller, controller))
                    {
                        _controller = null;
                    }
                }
            }
        }

        private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            var browser = _controller?.CoreWebView2;
            var session = _session;
            if (!ReferenceEquals(sender, browser) || session is null ||
                session.IsCancellationRequested || args.Source != StreamingConstants.Page)
            {
                return;
            }

            try
            {
                using var message = JsonDocument.Parse(args.WebMessageAsJson);
                var root = message.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "loaded":
                        if (root.TryGetProperty("protocolVersion", out var version) &&
                            version.GetString() == StreamingConstants.BridgeProtocolVersion)
                        {
                            _pageReady?.TrySetResult();
                        }
                        else
                        {
                            Fail(StreamingConstants.InitializationFailed);
                        }
                        break;
                    case "token":
                        var requestId = root.GetProperty("id").GetInt32();
                        var token = await _getAccessToken!(session.Token);
                        if (ReferenceEquals(session, _session) && !session.IsCancellationRequested)
                        {
                            browser!.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "token", id = requestId, token }));
                        }

                        break;
                    case "prepared":
                        if (_startBarriers.TryGetValue(root.GetProperty("id").GetInt32(), out var barrier))
                        {
                            barrier.TrySetResult();
                        }
                        break;
                    case "ready":
                        var deviceId = root.GetProperty("deviceId").GetString();
                        if (!string.IsNullOrWhiteSpace(deviceId))
                        {
                            _isDeviceReady = true;
                            if (_resetRequired && _connection is null)
                            {
                                _resetRequired = false;
                                _connection = Task.FromResult(deviceId);
                            }
                            _ready?.TrySetResult(deviceId);
                        }

                        break;
                    case "state":
                        if (!_isDeviceReady)
                        {
                            break;
                        }
                        _trackUri = root.GetProperty("trackUri").GetString();
                        var playing = root.GetProperty("playing").GetBoolean();
                        if (playing)
                        {
                            OnBrandingTick(this, EventArgs.Empty);
                        }

                        PlayingChanged?.Invoke(this, playing);
                        ModesChanged?.Invoke(this, new PlaybackModes(root.GetProperty("shuffle").GetBoolean(), root.GetProperty("repeatMode").GetInt32()));
                        ProgressChanged?.Invoke(this, new PlaybackProgress(
                            root.GetProperty("position").GetInt32(), root.GetProperty("duration").GetInt32(),
                            root.GetProperty("canSeek").GetBoolean(), root.GetProperty("trackUri").GetString(),
                            root.GetProperty("contextUri").GetString(), root.GetProperty("trackName").GetString(),
                            root.GetProperty("artists").GetString(),
                            root.TryGetProperty("originalTrackUri", out var originalTrackUri) ? originalTrackUri.GetString() : null,
                            root.TryGetProperty("artworkUrl", out var artworkUrl) ? artworkUrl.GetString() : null,
                            root.GetProperty("albumName").GetString()));
                        break;
                    case "error":
                        HandleSdkError(root.GetProperty("code").GetString());
                        break;
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (ReferenceEquals(session, _session) && !session.IsCancellationRequested)
                {
                    Fail(ErrorMessages.From(exception));
                }
            }
        }

        private void Fail(string message)
        {
            _resetRequired = true;
            _isDeviceReady = false;
            _trackUri = null;
            _connection = null;
            foreach (var barrier in _startBarriers.Values)
            {
                barrier.TrySetException(new InvalidOperationException(message));
            }
            PlayingChanged?.Invoke(this, false);
            ProgressChanged?.Invoke(this, new PlaybackProgress(0, 0, false, null));
            _pageReady?.TrySetException(new InvalidOperationException(message));
            if (_ready?.TrySetException(new InvalidOperationException(message)) != true)
            {
                PlaybackError?.Invoke(this, message);
            }
        }

        private void ResetCore()
        {
            _resetRequired = false;
            foreach (var barrier in _startBarriers.Values)
            {
                barrier.TrySetCanceled();
            }
            _startBarriers.Clear();
            _isDeviceReady = false;
            _trackUri = null;
            _brandingTimer.Stop();
            _brandingMonitor?.Dispose();
            _brandingMonitor = null;
            _environment = null;
            _session?.Cancel();
            _session?.Dispose();
            _session = null;
            _ready?.TrySetCanceled();
            _ready = null;
            _pageReady?.TrySetCanceled();
            _pageReady = null;
            _initialization = null;
            _connection = null;
            _getAccessToken = null;
            if (_controller is not null)
            {
                _controller.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                _controller.Close();
                _controller = null;
            }
        }
    }
}

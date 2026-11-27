using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using KK.SFPlayer.Views;
using KK.SFPlayer.Services;
using KK.SFPlayer.ViewModels;
using System;

namespace KK.SFPlayer
{
    public partial class App : Application
    {
        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var settings = new SettingsStore();
                var playback = new WebPlaybackEngine(() => desktop.MainWindow?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
                var player = new MPlayerService(settings, playback: playback);
                var viewModel = new MainViewModel(player, settings, new StartupService());
                playback.PlaybackError += (_, message) => viewModel.Playback.ReportError(message);
                playback.PlaybackWarning += (_, message) => viewModel.State.Status = message;
                desktop.MainWindow = new MainWindow { DataContext = viewModel };
                desktop.MainWindow.Opened += async (_, _) =>
                {
                    try
                    {
                        await playback.InitializeAsync();
                    }
                    catch (Exception exception)
                    {
                        viewModel.State.Status = ErrorMessages.From(exception);
                    }
                };
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}

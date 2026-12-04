using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System;
using System.ComponentModel;
using KK.SFPlayer.ViewModels;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Models.Records;
using Avalonia.VisualTree;

namespace KK.SFPlayer.Views
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _volumeCloseTimer = new()
        {
            Interval = TimeSpan.FromMilliseconds(StreamingConstants.VolumePopupCloseDelayMilliseconds),
        };
        private IPointer? _volumePointer;
        private PixelPoint _normalPosition;
        private WindowState _normalWindowState;
        private bool _changingMode;

        public MainWindow()
        {
            InitializeComponent();
            SizeChanged += OnWindowSizeChanged;
            CompactPlayer.ExitRequested += (_, _) =>
            {
                if (DataContext is MainViewModel model)
                {
                    model.IsCompactMode = false;
                }
            };
            _volumeCloseTimer.Tick += OnVolumeCloseTick;
            VolumePopup.Closed += (_, _) =>
            {
                _volumeCloseTimer.Stop();
                if (VolumeSlider.IsKeyboardFocusWithin)
                {
                    VolumeButton.Focus();
                }
            };
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, OnSearchOutsidePressed, RoutingStrategies.Tunnel);
            ProgressSlider.AddHandler(PointerPressedEvent, OnSeekPointerPressed, RoutingStrategies.Tunnel);
            ProgressSlider.AddHandler(PointerReleasedEvent, OnSeekPointerReleased, RoutingStrategies.Bubble, true);
            ProgressSlider.AddHandler(KeyDownEvent, OnSeekKeyDown, RoutingStrategies.Tunnel);
            ProgressSlider.AddHandler(KeyUpEvent, OnSeekKeyUp, RoutingStrategies.Tunnel);
            Deactivated += (_, _) =>
            {
                VolumePopup.IsOpen = false;
                (DataContext as MainViewModel)?.Playback.CommitSeek();
            };
            PlaylistsList.AddHandler(ScrollViewer.ScrollChangedEvent, OnPlaylistsScrolled);
            Opened += async (_, _) =>
            {
                if (DataContext is MainViewModel viewModel)
                {
                    viewModel.PropertyChanged += OnViewModelPropertyChanged;
                    await viewModel.InitializeAsync();
                }
            };
            Closed += (_, _) =>
            {
                _volumeCloseTimer.Stop();
                VolumePopup.IsOpen = false;
                if (DataContext is MainViewModel viewModel)
                {
                    viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                    viewModel.Dispose();
                }
            };
        }

        private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (!_changingMode && DataContext is MainViewModel { IsCompactMode: false } model &&
                e.NewSize.Width >= WindowConstants.MinimumWidth && e.NewSize.Height >= WindowConstants.MinimumHeight)
            {
                model.WindowWidth = e.NewSize.Width;
                model.WindowHeight = e.NewSize.Height;
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainViewModel.IsCompactMode) || sender is not MainViewModel model)
            {
                return;
            }
            _changingMode = true;
            try
            {
                VolumePopup.IsOpen = false;
                model.Playback.CommitSeek();
                MinWidth = 0;
                MinHeight = 0;
                if (model.IsCompactMode)
                {
                    _normalPosition = Position;
                    _normalWindowState = WindowState;
                    WindowState = WindowState.Normal;
                    CanResize = false;
                    MaxWidth = CompactPlayerConstants.Width;
                    MaxHeight = CompactPlayerConstants.Height;
                    SetCurrentValue(WidthProperty, CompactPlayerConstants.Width);
                    SetCurrentValue(HeightProperty, CompactPlayerConstants.Height);
                    MinWidth = CompactPlayerConstants.Width;
                    MinHeight = CompactPlayerConstants.Height;
                    var area = Screens.ScreenFromPoint(Position)?.WorkingArea;
                    if (area is { } screen)
                    {
                        Position = new PixelPoint(
                            Math.Clamp(Position.X, screen.X, Math.Max(screen.X, screen.Right - (int)(CompactPlayerConstants.Width * RenderScaling))),
                            Math.Clamp(Position.Y, screen.Y, Math.Max(screen.Y, screen.Bottom - (int)(CompactPlayerConstants.Height * RenderScaling))));
                    }
                }
                else
                {
                    MaxWidth = WindowConstants.MaximumWidth;
                    MaxHeight = WindowConstants.MaximumHeight;
                    MinWidth = WindowConstants.MinimumWidth;
                    MinHeight = WindowConstants.MinimumHeight;
                    SetCurrentValue(WidthProperty, model.WindowWidth);
                    SetCurrentValue(HeightProperty, model.WindowHeight);
                    Position = _normalPosition;
                    CanResize = true;
                    WindowState = _normalWindowState;
                }
            }
            finally
            {
                _changingMode = false;
            }
        }

        private void OnArtworkPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.ClickCount == 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
                e.Source is Visual source && source is not Button &&
                source.FindAncestorOfType<Button>() is null && DataContext is MainViewModel { Playback.HasCurrentTrack: true } model)
            {
                model.IsCompactMode = true;
                e.Handled = true;
            }
        }

        private void OnSearchHeaderPointerMoved(object? sender, PointerEventArgs e)
        {
            var left = (Bounds.Width - SearchConstants.FieldWidth) / 2;
            var x = e.GetPosition(this).X;
            if (x >= left && x <= left + SearchConstants.FieldWidth)
            {
                OnSearchPointerEntered(sender, e);
            }
            else
            {
                SearchOverlay.ScheduleAutoClose();
            }
        }

        private void OnSearchPointerEntered(object? sender, PointerEventArgs e)
        {
            SearchOverlay.CancelAutoClose();
            (DataContext as MainViewModel)?.Search.Open();
        }

        private void OnSearchPointerExited(object? sender, PointerEventArgs e) => SearchOverlay.ScheduleAutoClose();

        private void OnSearchOutsidePressed(object? sender, PointerPressedEventArgs e)
        {
            if (DataContext is MainViewModel { Search.IsOpen: true } model && e.Source is Visual visual && !SearchOverlay.ContainsInput(visual))
            {
                model.Search.Close();
            }
        }

        private void OnPickerBackgroundPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is Visual visual && !ReferenceEquals(visual, PlaylistPicker) && !PlaylistPicker.IsVisualAncestorOf(visual))
            {
                (DataContext as MainViewModel)?.Search.Close();
            }
        }

        private void OnAddPlaylistTapped(object? sender, TappedEventArgs e)
        {
            if (sender is Control { DataContext: PlaylistInfo playlist } && DataContext is MainViewModel model &&
                model.Search.AddToPlaylistCommand.CanExecute(playlist))
            {
                model.Search.AddToPlaylistCommand.Execute(playlist);
                e.Handled = true;
            }
        }

        private void OnVolumePointerEntered(object? sender, PointerEventArgs e)
        {
            _volumeCloseTimer.Stop();
            VolumePopup.IsOpen = true;
        }

        private void OnVolumePointerExited(object? sender, PointerEventArgs e)
        {
            _volumePointer = e.Pointer;
            _volumeCloseTimer.Start();
        }

        private void OnVolumeClick(object? sender, RoutedEventArgs e) => VolumePopup.IsOpen = true;

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && DataContext is MainViewModel model && (model.Search.IsOpen || model.Search.IsPickerOpen))
            {
                model.Search.Close();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && DataContext is MainViewModel { IsSettingsOpen: false })
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && VolumePopup.IsOpen)
            {
                VolumePopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void OnVolumeCloseTick(object? sender, EventArgs e)
        {
            if (VolumeButton.IsPointerOver || VolumePanel.IsPointerOver)
            {
                _volumeCloseTimer.Stop();
                return;
            }

            if (_volumePointer?.Captured is Visual captured &&
                (ReferenceEquals(captured, VolumeSlider) || VolumeSlider.IsVisualAncestorOf(captured)))
            {
                return;
            }

            _volumeCloseTimer.Stop();
            VolumePopup.IsOpen = false;
        }

        private void OnPlaylistsScrolled(object? sender, ScrollChangedEventArgs e)
        {
            if (e.OffsetDelta.Y > 0 && e.Source is ScrollViewer scroll &&
                scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 100 &&
                DataContext is MainViewModel viewModel && viewModel.Library.LoadMorePlaylistsCommand.CanExecute(null))
            {
                viewModel.Library.LoadMorePlaylistsCommand.Execute(null);
            }
        }

        private void OnSeekPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(ProgressSlider).Properties.IsLeftButtonPressed)
            {
                (DataContext as MainViewModel)?.Playback.BeginSeek();
            }
        }

        private void OnSeekPointerReleased(object? sender, PointerReleasedEventArgs e) => (DataContext as MainViewModel)?.Playback.CommitSeek();

        private void OnSeekKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            {
                (DataContext as MainViewModel)?.Playback.BeginSeek();
            }
        }

        private void OnSeekKeyUp(object? sender, KeyEventArgs e) => (DataContext as MainViewModel)?.Playback.CommitSeek();

        private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        }

        private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnResizePointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is Control { Tag: string tag } && Enum.TryParse<WindowEdge>(tag, out var edge) &&
                e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginResizeDrag(edge, e);
                e.Handled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}

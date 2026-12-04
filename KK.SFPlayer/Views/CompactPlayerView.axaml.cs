using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using KK.SFPlayer.Services;
using KK.SFPlayer.Constants;
using KK.SFPlayer.ViewModels;

namespace KK.SFPlayer.Views
{
    public partial class CompactPlayerView : UserControl
    {
        public static readonly StyledProperty<Bitmap?> ArtworkProperty =
            AvaloniaProperty.Register<CompactPlayerView, Bitmap?>(nameof(Artwork));

        private IPointer? _artworkPointer;
        private PixelPoint _artworkDragStart;
        private PixelPoint _artworkWindowStart;
        private bool _isArtworkDragging;

        public CompactPlayerView()
        {
            InitializeComponent();
            SeekSlider.AddHandler(PointerPressedEvent, OnSeekPressed, RoutingStrategies.Tunnel);
            SeekSlider.AddHandler(PointerReleasedEvent, OnSeekReleased, RoutingStrategies.Bubble, true);
            SeekSlider.AddHandler(KeyDownEvent, OnSeekKeyDown, RoutingStrategies.Tunnel);
            SeekSlider.AddHandler(KeyUpEvent, OnSeekKeyUp, RoutingStrategies.Tunnel);
            ApplyArtwork();
        }

        public event EventHandler? ExitRequested;

        public Bitmap? Artwork
        {
            get => GetValue(ArtworkProperty);
            set => SetValue(ArtworkProperty, value);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ArtworkProperty &&
                this.FindControl<Image>("ArtworkImage") is not null)
            {
                ApplyArtwork();
            }
        }

        private void ApplyArtwork()
        {
            ArtworkImage.Source = Artwork;
            ArtworkPlaceholder.IsVisible = Artwork is null;
            var color = ArtworkPalette.GetAccent(Artwork);
            var origin = new RelativePoint(1d / 6, 0.5, RelativeUnit.Relative);
            Glow.Fill = new RadialGradientBrush
            {
                Center = origin,
                GradientOrigin = origin,
                RadiusX = new RelativeScalar(0.9, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.7, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(70, color.R, color.G, color.B), 0),
                    new GradientStop(Color.FromArgb(25, color.R, color.G, color.B), 0.55),
                    new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1),
                ],
            };
            var center = Color.FromRgb((byte)(color.R * 0.4 + 9), (byte)(color.G * 0.4 + 7), (byte)(color.B * 0.4 + 12));
            var edge = Color.FromRgb((byte)(color.R * 0.14 + 9), (byte)(color.G * 0.14 + 7), (byte)(color.B * 0.14 + 12));
            Surface.Fill = new RadialGradientBrush
            {
                Center = origin,
                GradientOrigin = origin,
                RadiusX = new RelativeScalar(0.9, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.7, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(center, 0),
                    new GradientStop(Color.FromArgb(230, center.R, center.G, center.B), 0.3),
                    new GradientStop(Color.FromArgb(140, edge.R, edge.G, edge.B), 0.7),
                    new GradientStop(Color.FromArgb(0, edge.R, edge.G, edge.B), 1),
                ],
            };
        }

        private void OnArtworkPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }
            if (e.ClickCount == 2)
            {
                EndArtworkDrag();
                ExitRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                _artworkDragStart = window.PointToScreen(e.GetPosition(window));
                _artworkWindowStart = window.Position;
                _artworkPointer = e.Pointer;
                _isArtworkDragging = false;
                e.Pointer.Capture(ArtworkBorder);
            }
        }

        private void OnArtworkPointerMoved(object? sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(_artworkPointer, e.Pointer) || TopLevel.GetTopLevel(this) is not Window window)
            {
                return;
            }
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                EndArtworkDrag();
                return;
            }
            var current = window.PointToScreen(e.GetPosition(window));
            var dx = current.X - _artworkDragStart.X;
            var dy = current.Y - _artworkDragStart.Y;
            if (!_isArtworkDragging && Math.Abs(dx) < CompactPlayerConstants.DragThreshold && Math.Abs(dy) < CompactPlayerConstants.DragThreshold)
            {
                return;
            }
            _isArtworkDragging = true;
            window.Position = new PixelPoint(_artworkWindowStart.X + dx, _artworkWindowStart.Y + dy);
            e.Handled = true;
        }

        private void OnArtworkPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                EndArtworkDrag();
            }
        }

        private void OnArtworkPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndArtworkDrag();

        private void EndArtworkDrag()
        {
            var pointer = _artworkPointer;
            _artworkPointer = null;
            _isArtworkDragging = false;
            if (pointer?.Captured == ArtworkBorder)
            {
                pointer.Capture(null);
            }
        }

        private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source ||
                ReferenceEquals(source, ArtworkBorder) || ArtworkBorder.IsVisualAncestorOf(source) ||
                source is Button or Slider || source.GetVisualAncestors().Any(visual => visual is Button or Slider))
            {
                return;
            }
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.BeginMoveDrag(e);
                e.Handled = true;
            }
        }

        private void OnSeekPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(SeekSlider).Properties.IsLeftButtonPressed)
            {
                (DataContext as PlaybackViewModel)?.BeginSeek();
            }
        }

        private void OnSeekReleased(object? sender, PointerReleasedEventArgs e) => (DataContext as PlaybackViewModel)?.CommitSeek();

        private void OnSeekKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            {
                (DataContext as PlaybackViewModel)?.BeginSeek();
            }
        }

        private void OnSeekKeyUp(object? sender, KeyEventArgs e) => (DataContext as PlaybackViewModel)?.CommitSeek();
    }
}

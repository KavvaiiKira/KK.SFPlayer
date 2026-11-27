using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace KK.SFPlayer.Controls
{
    public partial class EqualizerStrip : UserControl
    {
        public static readonly StyledProperty<bool> IsPlayingProperty =
            AvaloniaProperty.Register<EqualizerStrip, bool>(nameof(IsPlaying));

        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
        private double _phase;
        private bool _attached;

        public EqualizerStrip()
        {
            InitializeComponent();
            _timer.Tick += (_, _) =>
            {
                _phase += 0.3;
                UpdateBars();
            };
        }

        public bool IsPlaying
        {
            get => GetValue(IsPlayingProperty);
            set => SetValue(IsPlayingProperty, value);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _attached = true;
            UpdateAnimation();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _attached = false;
            _timer.Stop();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsPlayingProperty || change.Property == IsVisibleProperty)
            {
                UpdateAnimation();
            }
        }

        private void UpdateAnimation()
        {
            if (_attached && IsVisible && IsPlaying)
            {
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
            UpdateBars();
        }

        private void UpdateBars()
        {
            if (this.FindControl<Grid>("Bars") is not { } bars)
            {
                return;
            }
            for (var index = 0; index < bars.Children.Count; index++)
            {
                if (bars.Children[index].RenderTransform is ScaleTransform transform)
                {
                    transform.ScaleY = IsPlaying ? 0.2 + 0.7 * Math.Abs(Math.Sin(_phase + index * 1.3)) : 0.03;
                }
            }
        }
    }
}

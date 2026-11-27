using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;
using KK.SFPlayer.ViewModels;
using KK.SFPlayer.Constants;

namespace KK.SFPlayer.Views
{
    public partial class SearchView : UserControl
    {
        private readonly DispatcherTimer _closeTimer = new()
        {
            Interval = TimeSpan.FromMilliseconds(SearchConstants.AutoCloseDelayMilliseconds),
        };
        private SearchViewModel? _model;

        public SearchView()
        {
            InitializeComponent();
            _closeTimer.Tick += OnCloseTimerTick;
            SearchInput.GotFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (SearchInput.IsKeyboardFocusWithin)
                {
                    SearchInput.SelectAll();
                }
            });
            SearchInput.LostFocus += (_, _) => ScheduleAutoClose();
            ResultsList.AddHandler(ScrollViewer.ScrollChangedEvent, OnResultsScrolled);
            DataContextChanged += (_, _) => UpdateModel();
        }

        public bool ContainsInput(Visual visual) => SearchField.IsVisualAncestorOf(visual) ||
            SearchResults.IsVisualAncestorOf(visual) || ReferenceEquals(SearchField, visual) || ReferenceEquals(SearchResults, visual);

        public void ScheduleAutoClose()
        {
            if (_model?.IsOpen == true)
            {
                _closeTimer.Start();
            }
        }

        public void CancelAutoClose() => _closeTimer.Stop();

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            UpdateModel();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _closeTimer.Stop();
            if (_model is not null)
            {
                _model.PropertyChanged -= OnModelChanged;
                _model = null;
            }
            base.OnDetachedFromVisualTree(e);
        }

        private void UpdateModel()
        {
            if (_model is not null)
            {
                _model.PropertyChanged -= OnModelChanged;
            }
            _model = DataContext as SearchViewModel;
            if (_model is not null)
            {
                _model.PropertyChanged += OnModelChanged;
            }
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SearchViewModel.IsOpen) && _model?.IsOpen != true)
            {
                CancelAutoClose();
            }
            if (e.PropertyName == nameof(SearchViewModel.IsOpen) && _model?.IsOpen == true)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_model?.IsOpen == true && IsEffectivelyVisible)
                    {
                        SearchInput.SelectAll();
                    }
                });
            }
        }

        private void OnSearchPointerEntered(object? sender, PointerEventArgs e) => CancelAutoClose();

        private void OnSearchPointerExited(object? sender, PointerEventArgs e) => ScheduleAutoClose();

        private void OnCloseTimerTick(object? sender, EventArgs e)
        {
            _closeTimer.Stop();
            if (!SearchField.IsPointerOver && !(SearchResults.IsEffectivelyVisible && SearchResults.IsPointerOver) &&
                !SearchInput.IsKeyboardFocusWithin)
            {
                _model?.Close();
            }
        }

        private void OnArtworkAttached(object? sender, VisualTreeAttachmentEventArgs e) => LoadArtwork(sender);

        private void OnArtworkDataContextChanged(object? sender, EventArgs e)
        {
            if (sender is Control control && control.IsAttachedToVisualTree())
            {
                LoadArtwork(sender);
            }
        }

        private static void LoadArtwork(object? sender)
        {
            if (sender is Control { DataContext: SearchTrackViewModel result })
            {
                result.EnsureArtwork();
            }
        }

        private void OnResultTapped(object? sender, TappedEventArgs e)
        {
            if (sender is Control { DataContext: SearchTrackViewModel result } &&
                DataContext is SearchViewModel model && model.PlayResultCommand.CanExecute(result))
            {
                model.PlayResultCommand.Execute(result);
                e.Handled = true;
            }
        }

        private async void OnResultsScrolled(object? sender, ScrollChangedEventArgs e)
        {
            if (e.OffsetDelta.Y > 0 && e.Source is ScrollViewer scroll &&
                scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 100 && DataContext is SearchViewModel model)
            {
                await model.LoadMoreAsync();
            }
        }
    }
}

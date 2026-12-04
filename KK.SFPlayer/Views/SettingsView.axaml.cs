using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using KK.SFPlayer.ViewModels;

namespace KK.SFPlayer.Views
{
    public partial class SettingsView : UserControl
    {
        private SettingsViewModel? _viewModel;

        public SettingsView()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (_viewModel is not null)
                {
                    _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                }
                _viewModel = DataContext as SettingsViewModel;
                if (_viewModel is not null)
                {
                    _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                }
            };
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(SettingsViewModel.IsLogoutConfirmationOpen))
            {
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (_viewModel?.IsLogoutConfirmationOpen == true)
                {
                    CancelLogoutButton.Focus();
                }
                else if (_viewModel?.IsConnected == true)
                {
                    LogoutButton.Focus();
                }
            });
        }
    }
}

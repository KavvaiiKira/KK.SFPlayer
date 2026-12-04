using KK.SFPlayer.Constants;
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KK.SFPlayer.Services;

namespace KK.SFPlayer.ViewModels
{
    public partial class SettingsViewModel : ObservableObject
    {
        private const string ClientIdPattern = "\\A[0-9a-fA-F]{32}\\z";

        private readonly Action<string, bool, int> _save;
        private readonly Action _close;
        private readonly Action _logout;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(LogoutCommand))]
        [NotifyCanExecuteChangedFor(nameof(ConfirmLogoutCommand))]
        private bool _isConnected;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ConfirmLogoutCommand))]
        private bool _isLogoutConfirmationOpen;

        [ObservableProperty]
        private string _clientId = string.Empty;

        [ObservableProperty]
        private string _signInPort = AuthenticationConstants.DefaultSignInPort.ToString(CultureInfo.InvariantCulture);

        [ObservableProperty]
        private bool _startWithWindows;

        [ObservableProperty]
        private bool _startupAvailable;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasError))]
        private string _error = string.Empty;

        internal SettingsViewModel(Action<string, bool, int> save, Action close, Action logout)
        {
            _save = save;
            _close = close;
            _logout = logout;
        }

        public bool CanConfirmLogout => IsConnected && IsLogoutConfirmationOpen;

        public bool HasError => !string.IsNullOrEmpty(Error);

        internal static bool IsValidClientId(string? clientId) =>
            clientId is not null && Regex.IsMatch(clientId, ClientIdPattern);

        internal void Open(string clientId, bool startWithWindows, bool startupAvailable, int signInPort)
        {
            ClientId = clientId;
            SignInPort = signInPort.ToString(CultureInfo.InvariantCulture);
            StartWithWindows = startWithWindows;
            StartupAvailable = startupAvailable;
            Error = string.Empty;
            IsLogoutConfirmationOpen = false;
        }

        [RelayCommand]
        private void Save()
        {
            var clientId = ClientId.Trim();
            if (clientId.Length > 0 && !IsValidClientId(clientId))
            {
                Error = SettingsConstants.InvalidClientId;
                return;
            }

            if (!int.TryParse(SignInPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port < 0 || port > AuthenticationConstants.MaximumPort)
            {
                Error = SettingsConstants.InvalidSignInPort;
                return;
            }

            try
            {
                _save(clientId, StartWithWindows, port);
                _close();
            }
            catch (Exception exception)
            {
                Error = ErrorMessages.From(exception);
            }
        }

        partial void OnIsConnectedChanged(bool value)
        {
            if (!value)
            {
                IsLogoutConfirmationOpen = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsConnected))]
        private void Logout()
        {
            Error = string.Empty;
            IsLogoutConfirmationOpen = true;
        }

        [RelayCommand]
        private void CancelLogout() => IsLogoutConfirmationOpen = false;

        [RelayCommand(CanExecute = nameof(CanConfirmLogout))]
        private void ConfirmLogout()
        {
            if (!CanConfirmLogout)
            {
                return;
            }
            try
            {
                _logout();
                IsLogoutConfirmationOpen = false;
                Error = string.Empty;
            }
            catch (Exception exception)
            {
                Error = ErrorMessages.From(exception);
            }
        }

        [RelayCommand]
        private void Cancel() => _close();
    }
}

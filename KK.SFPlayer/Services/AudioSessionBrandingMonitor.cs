using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using KK.SFPlayer.Constants;

namespace KK.SFPlayer.Services
{
    internal sealed class AudioSessionBrandingMonitor : IDisposable
    {
        private readonly Dictionary<string, MMDevice> _devices = [];
        private readonly object _sync = new();
        private readonly int _browserProcessId;
        private int _disposed;

        public AudioSessionBrandingMonitor(int browserProcessId) => _browserProcessId = browserProcessId;

        public void RefreshDevices()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                using var enumerator = new MMDeviceEnumerator();
                using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var device in devices)
                {
                    if (_devices.ContainsKey(device.ID))
                    {
                        device.Dispose();
                        continue;
                    }

                    try
                    {
                        var manager = device.AudioSessionManager;
                        manager.OnSessionCreated += OnSessionCreated;
                        _ = manager.Sessions.Count;
                        _devices.Add(device.ID, device);
                    }
                    catch (COMException)
                    {
                        device.Dispose();
                    }
                }
            }
        }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            lock (_sync)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                foreach (var device in _devices.Values)
                {
                    device.AudioSessionManager.OnSessionCreated -= OnSessionCreated;
                    device.Dispose();
                }

                _devices.Clear();
            }
        }

        private void OnSessionCreated(object sender, AudioSessionControl session)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            using (session)
            {
                try
                {
                    if (Volatile.Read(ref _disposed) == 0 && PlaybackProcessOwnership.Contains((int)session.GetProcessID, _browserProcessId))
                    {
                        AudioSessionBranding.Apply(session, ApplicationConstants.AppName, AudioSessionBranding.IconLocation);
                    }
                }
                catch (COMException)
                {
                }
            }
        }
    }
}

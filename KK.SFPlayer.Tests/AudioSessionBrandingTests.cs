using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KK.SFPlayer.Constants;
using KK.SFPlayer.Services;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Xunit;

namespace KK.SFPlayer.Tests
{
    public sealed class AudioSessionBrandingTests
    {
        [Fact]
        public void PlaybackOwnershipIncludesChildProcessesAndRejectsUnrelatedProcesses()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            Assert.True(PlaybackProcessOwnership.Contains(Environment.ProcessId, Environment.ProcessId));
            Assert.False(PlaybackProcessOwnership.Contains(0, Environment.ProcessId));
            using var child = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                Arguments = "/c set /p wait=",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            });
            Assert.NotNull(child);
            try
            {
                Assert.True(PlaybackProcessOwnership.Contains(child.Id, Environment.ProcessId));
                Assert.False(PlaybackProcessOwnership.Contains(Environment.ProcessId, child.Id));
            }
            finally
            {
                child.StandardInput.WriteLine();
                if (!child.WaitForExit(2000))
                {
                    child.Kill();
                }
            }
        }

        [Fact]
        public async Task NewSessionReceivesBrandingWithoutPolling()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            using var monitor = new AudioSessionBrandingMonitor(Environment.ProcessId);
            await Task.Run(monitor.RefreshDevices);
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var client = device.CreateAudioClient();
            var sessionId = Guid.NewGuid();
            client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 1000000, 0, client.MixFormat, sessionId);
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(3))
            {
                device.AudioSessionManager.RefreshSessions();
                var sessions = device.AudioSessionManager.Sessions;
                for (var index = 0; index < sessions.Count; index++)
                {
                    using var session = sessions[index];
                    if (session.GetSessionIdentifier.Contains(sessionId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                        session.IconPath == AudioSessionBranding.IconLocation &&
                        session.DisplayName == ApplicationConstants.AppName)
                    {
                        return;
                    }
                }

                await Task.Delay(10);
            }

            Assert.Fail("The newly created session was not branded by its creation notification.");
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FreeLibrary(IntPtr module);

        [Fact]
        public void MixerIconCanBeExtractedFromApplicationExecutable()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var executable = Path.Combine(AppContext.BaseDirectory, ApplicationConstants.AppName + ".exe");
            Assert.Equal(executable + ",-32512", AudioSessionBranding.IconLocation);
            var module = LoadLibraryEx(executable, IntPtr.Zero, 0x22);
            Assert.NotEqual(IntPtr.Zero, module);
            try
            {
                Assert.NotEqual(IntPtr.Zero, FindResource(module, new IntPtr(AudioSessionConstants.IconResourceId), new IntPtr(14)));
            }
            finally
            {
                FreeLibrary(module);
            }

            var count = ExtractIconEx(executable, -AudioSessionConstants.IconResourceId, out var large, out var small, 1);
            try
            {
                Assert.True(count > 0);
                Assert.NotEqual(IntPtr.Zero, large);
                Assert.NotEqual(IntPtr.Zero, small);
            }
            finally
            {
                if (large != IntPtr.Zero)
                {
                    DestroyIcon(large);
                }

                if (small != IntPtr.Zero)
                {
                    DestroyIcon(small);
                }
            }
        }

        [Fact]
        public void NamesOnlyOwnedAudioSessionWithoutChangingVolumeOrMute()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var icon = AudioSessionBranding.IconLocation;
            using var output = new WasapiPlayerBuilder().Build();
            output.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
            output.Volume = 0;
            output.Play();
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioSessionManager.RefreshSessions();
            var sessions = device.AudioSessionManager.Sessions;
            AudioSessionControl? owned = null;
            for (var index = 0; index < sessions.Count; index++)
            {
                var session = sessions[index];
                if (session.GetProcessID == Environment.ProcessId)
                {
                    owned = session;
                    break;
                }

                session.Dispose();
            }

            Assert.NotNull(owned);
            using (owned)
            {
                var name = owned.DisplayName;
                var volume = owned.SimpleAudioVolume.Volume;
                var muted = owned.SimpleAudioVolume.Mute;
                Assert.Equal(0, AudioSessionBranding.Apply(new HashSet<int> { int.MaxValue }, ApplicationConstants.AppName, icon, CancellationToken.None));
                Assert.Equal(name, owned.DisplayName);
                Assert.True(AudioSessionBranding.Apply(new HashSet<int> { Environment.ProcessId }, ApplicationConstants.AppName, icon, CancellationToken.None) > 0);
                Assert.Equal(ApplicationConstants.AppName, owned.DisplayName);
                Assert.Equal(icon, owned.IconPath);
                Assert.Equal(AudioSessionConstants.GroupId, owned.GetGroupingParam());
                Assert.Equal(volume, owned.SimpleAudioVolume.Volume);
                Assert.Equal(muted, owned.SimpleAudioVolume.Mute);
            }

            output.Stop();
        }
    }
}

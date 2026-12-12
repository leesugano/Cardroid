using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace CardroidHost.Services;

/// <summary>
/// Controls Windows CoreAudio Master Volume/Mute, WMI Laptop Panel Brightness (CHUWI 14"),
/// Wi-Fi & Bluetooth Audio status, and safe Sleep/Shutdown for car power management.
/// </summary>
public sealed class SystemControlService
{
    #region CoreAudio COM Interop (Zero external dependency!)
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out nint ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(nint pNotify);
        int UnregisterControlChangeNotify(nint pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute(out bool pbMute);
    }

    private IAudioEndpointVolume? GetVolumeEndpoint()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, nint.Zero, out var volObj);
            return volObj as IAudioEndpointVolume;
        }
        catch
        {
            return null;
        }
    }
    #endregion

    public int GetMasterVolume()
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return 55;
        try
        {
            ep.GetMasterVolumeLevelScalar(out float scalar);
            return (int)Math.Round(scalar * 100f);
        }
        catch { return 55; }
    }

    public bool GetMuted()
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return false;
        try
        {
            ep.GetMute(out bool muted);
            return muted;
        }
        catch { return false; }
    }

    public int SetMasterVolume(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var ep = GetVolumeEndpoint();
        if (ep != null)
        {
            try
            {
                var ctx = Guid.Empty;
                ep.SetMasterVolumeLevelScalar(percent / 100f, ref ctx);
                if (percent > 0) ep.SetMute(false, ref ctx);
            }
            catch { }
        }
        return percent;
    }

    public bool ToggleMute()
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return false;
        try
        {
            ep.GetMute(out bool cur);
            var ctx = Guid.Empty;
            ep.SetMute(!cur, ref ctx);
            return !cur;
        }
        catch { return false; }
    }

    public int GetBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
            {
                return Convert.ToInt32(obj["CurrentBrightness"]);
            }
        }
        catch { /* Desktop external monitors don't expose WMI laptop brightness */ }
        return 85;
    }

    public int SetBrightness(int percent)
    {
        percent = Math.Clamp(percent, 10, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject obj in searcher.Get())
            {
                obj.InvokeMethod("WmiSetBrightness", [1u, (byte)percent]);
            }
        }
        catch { /* Software Night Dimmer handles external monitors cleanly */ }
        return percent;
    }

    public (bool connected, string ssid) GetWifiStatus()
    {
        bool online = NetworkInterface.GetIsNetworkAvailable();
        string ssid = "";
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(1500);
                foreach (var line in text.Split('\n'))
                {
                    var t = line.Trim();
                    if (t.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                    {
                        var idx = t.IndexOf(':');
                        if (idx > 0) ssid = t[(idx + 1)..].Trim();
                        break;
                    }
                }
            }
        }
        catch { }
        return (online, ssid);
    }

    public (string audioName, List<string> gamepads) GetAudioAndBluetoothDevices()
    {
        string audio = "Áudio do Sistema";
        var gamepads = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPClass, Status FROM Win32_PnPEntity WHERE Status='OK'");
            foreach (ManagementObject dev in searcher.Get())
            {
                var name = dev["Name"]?.ToString() ?? "";
                var cls = dev["PNPClass"]?.ToString() ?? "";
                if (cls.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase) &&
                    (name.Contains("Stereo", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("Car", StringComparison.OrdinalIgnoreCase) ||
                     name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase)))
                {
                    audio = name;
                }
                else if (name.Contains("Xbox", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Wireless Controller", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("DualSense", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("8BitDo", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Gamepad", StringComparison.OrdinalIgnoreCase))
                {
                    if (!gamepads.Contains(name)) gamepads.Add(name);
                }
            }
        }
        catch { }
        return (audio, gamepads);
    }

    public void OpenBluetoothAudioConnect()
    {
        try
        {
            // Triggers Windows Quick Action / Bluetooth audio reconnect panel cleanly
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
        }
        catch { }
    }

    [DllImport("PowrProf.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public void SleepPc()
    {
        try { SetSuspendState(false, false, false); } catch { }
    }

    public void ShutdownPc()
    {
        try
        {
            Process.Start(new ProcessStartInfo("shutdown", "/s /t 3")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }
}

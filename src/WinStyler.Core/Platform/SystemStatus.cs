using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Power;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;
using Windows.System.Power;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Platform;

// ============================================================================
//  Звук
// ============================================================================

public sealed record AudioState(float Volume, bool Muted, string DeviceName);

/// <summary>Громкость основного устройства вывода (Windows Core Audio).</summary>
public static class AudioService
{
    private static Guid _context = Guid.Empty;

    private static IAudioEndpointVolume? GetEndpoint(out string name)
    {
        name = "";
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device) != 0 || device == null)
                return null;

            name = DeviceName(device);
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var obj) != 0) return null;
            return obj as IAudioEndpointVolume;
        }
        catch
        {
            return null;
        }
    }

    private static string DeviceName(IMMDevice device)
    {
        try
        {
            if (device.OpenPropertyStore(0, out var store) != 0) return "";
            var key = new NativeMethods.PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
            if (store.GetValue(ref key, out var pv) != 0) return "";
            string name = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) ?? "" : "";
            NativeMethods.PropVariantClear(ref pv);
            return name;
        }
        catch
        {
            return "";
        }
    }

    public static AudioState? Get()
    {
        var ep = GetEndpoint(out var name);
        if (ep == null) return null;
        ep.GetMasterVolumeLevelScalar(out float v);
        ep.GetMute(out bool m);
        return new AudioState(v, m, name);
    }

    public static void SetVolume(float value)
    {
        var ep = GetEndpoint(out _);
        if (ep == null) return;
        ep.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 1), ref _context);
        if (value > 0) ep.SetMute(false, ref _context);
    }

    public static void SetMute(bool mute)
    {
        GetEndpoint(out _)?.SetMute(mute, ref _context);
    }
}

// ============================================================================
//  Сеть
// ============================================================================

public enum NetKind { None, Wifi, Ethernet, Other }

public sealed class NetworkStatus
{
    public NetKind Kind { get; set; }
    public bool Internet { get; set; }
    public string? Ssid { get; set; }
    public int Bars { get; set; }
}

public sealed record WifiNetwork(string Ssid, int Bars, bool Secured, WiFiAvailableNetwork Raw);

public static class NetworkService
{
    public static NetworkStatus GetStatus()
    {
        var st = new NetworkStatus();
        try
        {
            var p = NetworkInformation.GetInternetConnectionProfile();
            if (p == null) return st;
            st.Internet = p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
            if (p.IsWlanConnectionProfile)
            {
                st.Kind = NetKind.Wifi;
                try { st.Ssid = p.WlanConnectionProfileDetails?.GetConnectedSsid(); } catch { /* нужен доступ к расположению */ }
                st.Bars = p.GetSignalBars() ?? 0;
            }
            else
            {
                st.Kind = p.NetworkAdapter?.IanaInterfaceType == 6 ? NetKind.Ethernet : NetKind.Other;
            }
        }
        catch
        {
            // ignore
        }
        return st;
    }

    private static WiFiAdapter? _adapter;
    private static bool _adapterChecked;

    /// <summary>Wi-Fi адаптер или null, если его нет (или Windows не даёт к нему доступ).</summary>
    public static async Task<WiFiAdapter?> GetWifiAdapterAsync()
    {
        if (_adapterChecked) return _adapter;
        try
        {
            var access = await WiFiAdapter.RequestAccessAsync();
            if (access == WiFiAccessStatus.Allowed)
            {
                var list = await WiFiAdapter.FindAllAdaptersAsync();
                _adapter = list.FirstOrDefault();
            }
        }
        catch
        {
            _adapter = null;
        }
        _adapterChecked = true;
        return _adapter;
    }

    public static async Task<List<WifiNetwork>> ScanAsync(WiFiAdapter adapter)
    {
        try { await adapter.ScanAsync(); } catch { /* покажем то, что есть */ }
        try
        {
            return adapter.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrEmpty(n.Ssid))
                .GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.SignalBars).First())
                .OrderByDescending(n => n.SignalBars)
                .Select(n => new WifiNetwork(n.Ssid, n.SignalBars,
                    n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None),
                    n))
                .ToList();
        }
        catch
        {
            return new List<WifiNetwork>();
        }
    }

    public static async Task<WiFiConnectionStatus> ConnectAsync(WiFiAdapter adapter, WifiNetwork network, string? password)
    {
        try
        {
            var result = password == null
                ? await adapter.ConnectAsync(network.Raw, WiFiReconnectionKind.Automatic)
                : await adapter.ConnectAsync(network.Raw, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            return result.ConnectionStatus;
        }
        catch
        {
            return WiFiConnectionStatus.UnspecifiedFailure;
        }
    }

    public static async Task<Radio?> GetRadioAsync(RadioKind kind)
    {
        try
        {
            await Radio.RequestAccessAsync();
            var radios = await Radio.GetRadiosAsync();
            return radios.FirstOrDefault(r => r.Kind == kind);
        }
        catch
        {
            return null;
        }
    }

    public static async Task SetRadioAsync(Radio radio, bool on)
    {
        try { await radio.SetStateAsync(on ? RadioState.On : RadioState.Off); }
        catch { /* ignore */ }
    }
}

// ============================================================================
//  Bluetooth
// ============================================================================

public sealed record BluetoothDeviceInfo(string Name, bool Connected);

public static class BluetoothService
{
    private const string IsConnectedProp = "System.Devices.Aep.IsConnected";

    public static async Task<List<BluetoothDeviceInfo>> GetPairedAsync()
    {
        var result = new Dictionary<string, BluetoothDeviceInfo>();
        foreach (var selector in new[]
                 {
                     BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                     BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                 })
        {
            try
            {
                var devices = await DeviceInformation.FindAllAsync(selector, new[] { IsConnectedProp },
                    DeviceInformationKind.AssociationEndpoint);
                foreach (var d in devices)
                {
                    if (string.IsNullOrWhiteSpace(d.Name)) continue;
                    bool connected = d.Properties.TryGetValue(IsConnectedProp, out var v) && v is bool b && b;
                    if (!result.TryGetValue(d.Name, out var existing) || (!existing.Connected && connected))
                        result[d.Name] = new BluetoothDeviceInfo(d.Name, connected);
                }
            }
            catch
            {
                // ignore
            }
        }
        return result.Values.OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToList();
    }
}

// ============================================================================
//  Аккумулятор
// ============================================================================

public sealed record BatteryState(int Percent, bool Charging);

public static class BatteryService
{
    public static BatteryState? Get()
    {
        try
        {
            var report = Battery.AggregateBattery.GetReport();
            if (report.Status == BatteryStatus.NotPresent) return null;
            if (report.FullChargeCapacityInMilliwattHours is not int full || full <= 0) return null;
            int remaining = report.RemainingCapacityInMilliwattHours ?? 0;
            int percent = (int)Math.Round(100.0 * remaining / full);
            return new BatteryState(Math.Clamp(percent, 0, 100), report.Status == BatteryStatus.Charging);
        }
        catch
        {
            return null;
        }
    }
}

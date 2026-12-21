using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ModernTinyWall.Services;

/// <summary>
/// Reads connected networks and their categories from the Windows Network List Manager. This is read-only: the category is
/// never changed here, and TinyWall itself does not use it.
/// </summary>
internal static class WindowsNetworkReader
{
    private const int ConnectedNetworks = 1;
    private static readonly Guid NetworkListManagerClsid = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");

    public static WindowsNetworkSnapshot Read()
    {
        Dictionary<Guid, NetworkInterface> interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => Guid.TryParse(item.Id, out _))
                .GroupBy(item => Guid.Parse(item.Id))
                .ToDictionary(group => group.Key, group => group.First());
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            return WindowsNetworkSnapshot.Failed($"network adapters could not be listed: {ex.Message}");
        }

        var networks = new List<ObservedNetwork>();
        var attached = new HashSet<Guid>();
        try
        {
            var type = Type.GetTypeFromCLSID(NetworkListManagerClsid, throwOnError: true)!;
            var manager = (INetworkListManager)Activator.CreateInstance(type)!;
            var enumerator = manager.GetNetworks(ConnectedNetworks);
            while (enumerator.Next(1, out var network, out var fetched) == 0 && fetched == 1 && network is not null)
            {
                var adapters = new List<ObservedAdapter>();
                var connections = network.GetNetworkConnections();
                while (connections.Next(1, out var connection, out var count) == 0 && count == 1 && connection is not null)
                {
                    var adapterId = connection.GetAdapterId();
                    if (!attached.Add(adapterId))
                        continue;
                    adapters.Add(interfaces.TryGetValue(adapterId, out var item)
                        ? ToAdapter(item)
                        : new ObservedAdapter(adapterId.ToString("B"), "Unknown adapter", string.Empty, "Unknown"));
                }

                networks.Add(new ObservedNetwork(network.GetName(), ToCategory(network.GetCategory()),
                    network.get_IsConnectedToInternet(), adapters));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException or UnauthorizedAccessException)
        {
            return WindowsNetworkSnapshot.Failed($"the Windows Network List Manager could not be read: {ex.Message}");
        }

        var others = interfaces
            .Where(pair => !attached.Contains(pair.Key)
                && pair.Value.OperationalStatus == OperationalStatus.Up
                && pair.Value.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(pair => ToAdapter(pair.Value))
            .ToArray();
        return new WindowsNetworkSnapshot(networks, others, null);
    }

    private static ObservedAdapter ToAdapter(NetworkInterface item) =>
        new(item.Id, item.Name, item.Description, item.NetworkInterfaceType.ToString());

    private static WindowsNetworkCategory ToCategory(int value) => value switch
    {
        0 => WindowsNetworkCategory.Public,
        1 => WindowsNetworkCategory.Private,
        2 => WindowsNetworkCategory.DomainAuthenticated,
        _ => WindowsNetworkCategory.Unknown
    };

    // Only the leading members needed here are declared; each interface's vtable order must match netlistmgr.h.
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        IEnumNetworks GetNetworks(int flags);
    }

    [ComImport, Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworks
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetNewEnum();

        [PreserveSig]
        int Next(uint count, out INetwork? network, out uint fetched);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetName();

        void SetName([MarshalAs(UnmanagedType.BStr)] string name);

        [return: MarshalAs(UnmanagedType.BStr)]
        string GetDescription();

        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);

        Guid GetNetworkId();

        int GetDomainType();

        IEnumNetworkConnections GetNetworkConnections();

        void GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool get_IsConnectedToInternet();

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool get_IsConnected();

        int GetConnectivity();

        int GetCategory();
    }

    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworkConnections
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetNewEnum();

        [PreserveSig]
        int Next(uint count, out INetworkConnection? connection, out uint fetched);
    }

    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        INetwork GetNetwork();

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool get_IsConnectedToInternet();

        [return: MarshalAs(UnmanagedType.VariantBool)]
        bool get_IsConnected();

        int GetConnectivity();

        Guid GetConnectionId();

        Guid GetAdapterId();
    }
}

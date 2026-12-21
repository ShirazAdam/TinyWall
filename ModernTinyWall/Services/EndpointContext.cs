using System;
using System.Net;
using System.Net.Sockets;

namespace ModernTinyWall.Services;

internal static class EndpointContext
{
    internal static string Describe(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip))
            return "Address classification unavailable.";
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip))
            return "Loopback address (this device).";
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return "Unspecified address.";

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            switch (bytes)
            {
                case [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..]:
                    return "Private IPv4 address.";
                case [169, 254, ..]:
                    return "Link-local IPv4 address.";
                case [100, >= 64 and <= 127, ..]:
                    return "Shared IPv4 address (carrier-grade NAT).";
                case [>= 224 and <= 239, ..]:
                    return "Multicast IPv4 address.";
            }
        }
        else
        {
            if (ip.IsIPv6LinkLocal)
                return "Link-local IPv6 address.";
            if (ip.IsIPv6Multicast)
                return "Multicast IPv6 address.";
            if ((bytes[0] & 0xfe) == 0xfc)
                return "Unique-local IPv6 address.";
        }

        return "Other IP address; location and ownership are not verified.";
    }
}

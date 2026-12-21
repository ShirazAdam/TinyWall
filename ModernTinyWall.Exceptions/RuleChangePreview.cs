using System;
using System.Linq;
using System.Text;
using ModernTinyWall.TinyWall;

namespace ModernTinyWall.Exceptions;

public static class RuleChangePreview
{
    public static string Describe(ServerConfiguration before, ServerConfiguration after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var oldRules = before.ActiveProfile.AppExceptions.ToDictionary(rule => rule.Id);
        var newRules = after.ActiveProfile.AppExceptions.ToDictionary(rule => rule.Id);
        var text = new StringBuilder($"Profile: {after.ActiveProfileName}\n");
        foreach (var old in oldRules.Values)
        {
            if (!newRules.TryGetValue(old.Id, out var updated))
                Append(text, "Remove", old);
            else if (!SerialisationHelper.Serialise(old).SequenceEqual(SerialisationHelper.Serialise(updated)))
            {
                Append(text, "Before", old);
                Append(text, "After", updated);
            }
        }
        foreach (var added in newRules.Values.Where(rule => !oldRules.ContainsKey(rule.Id)))
            Append(text, "Add", added);
        if (text.ToString() == $"Profile: {after.ActiveProfileName}\n")
            text.AppendLine("No exception changes.");
        text.Append("The service may normalise rules; other firewall rules may also apply.");
        return text.ToString();
    }

    private static void Append(StringBuilder text, string action, FirewallExceptionV3 exception)
    {
        var subject = exception.Subject switch
        {
            ServiceSubject service => $"Service {service.ServiceName}, executable {service.ExecutablePath}",
            ExecutableSubject executable => $"Executable {executable.ExecutablePath}",
            AppContainerSubject package => $"Package {package.DisplayName} ({package.Sid})",
            GlobalSubject => "All applications",
            _ => $"Subject {exception.Subject.SubjectType}"
        };
        var duration = exception.Timer switch
        {
            AppExceptionTimer.Permanent => "permanent",
            AppExceptionTimer.UNTIL_REBOOT => "until restart",
            AppExceptionTimer.Invalid => "unknown",
            _ => $"{(int)exception.Timer} minutes from {exception.CreationDate:g}"
        };
        text.AppendLine($"\n{action}: {subject}\nDuration: {duration}\nChild processes inherit: {(exception.ChildProcessesInherit ? "yes" : "no")}");
        switch (exception.Policy)
        {
            case HardBlockPolicy:
                text.AppendLine("Block inbound and outbound, any protocol, address and port.");
                break;
            case UnrestrictedPolicy unrestricted:
                text.AppendLine($"Allow inbound and outbound, any protocol and port; remote addresses: {(unrestricted.LocalNetworkOnly ? "local subnet" : "any")}.");
                break;
            case TcpUdpPolicy tcp:
                text.AppendLine($"Allow TCP/UDP; remote addresses: {(tcp.LocalNetworkOnly ? "local subnet" : "any")}.");
                text.AppendLine($"Outbound remote TCP ports: {Ports(tcp.AllowedRemoteTcpConnectPorts)}; UDP: {Ports(tcp.AllowedRemoteUdpConnectPorts)}.");
                text.AppendLine($"Inbound local TCP ports: {Ports(tcp.AllowedLocalTcpListenerPorts)}; UDP: {Ports(tcp.AllowedLocalUdpListenerPorts)}.");
                break;
            case RuleListPolicy rules:
                foreach (var rule in rules.Rules)
                    text.AppendLine($"{rule.Action}, direction {rule.Direction}, protocol {rule.Protocol}; application {rule.Application ?? "any"}, service {rule.ServiceName ?? "any"}, package {rule.AppContainerSid ?? "any"}; remote addresses {Any(rule.RemoteAddresses)}, remote ports {Any(rule.RemotePorts)}, local addresses {Any(rule.LocalAddresses)}, local ports {Any(rule.LocalPorts)}, ICMP {Any(rule.IcmpTypesAndCodes)}.");
                if (rules.Rules.Count == 0)
                    text.AppendLine("No rules in this list.");
                break;
            default:
                text.AppendLine($"Policy {exception.Policy.PolicyType}: scope unavailable.");
                break;
        }
    }

    private static string Ports(string? value) => string.IsNullOrWhiteSpace(value) ? "none" : value;
    private static string Any(string? value) => string.IsNullOrWhiteSpace(value) ? "any" : value;
}

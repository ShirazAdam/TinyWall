using ModernTinyWall.TinyWall;
using ModernTinyWall.Windows;
using System;
using System.Collections.Generic;

namespace ModernTinyWall.Exceptions;

public static class ExceptionDescriptor
{
    public static ExceptionRow CreateRow(FirewallExceptionV3 exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var (name, subjectType, details) = DescribeSubject(exception.Subject);
        return new ExceptionRow(
            exception.Id,
            name,
            subjectType,
            details,
            DescribePolicy(exception.Policy),
            exception.CreationDate.ToString("yyyy/MM/dd HH:mm"),
            exception.Subject is ExecutableSubject executable
                ? PathMapper.Instance.ConvertPathIgnoreErrors(executable.ExecutablePath, PathFormat.Win32) : string.Empty,
            exception.Subject is AppContainerSubject app ? $"{app.DisplayName}_{app.PublisherId}" : string.Empty,
            DescribeDuration(exception),
            exception.Subject is ServiceSubject service ? service.ServiceName : string.Empty);
    }

    private static string DescribeDuration(FirewallExceptionV3 exception)
    {
        return exception.Timer switch
        {
            AppExceptionTimer.Permanent => "Permanent",
            AppExceptionTimer.UNTIL_REBOOT => "Until restart",
            AppExceptionTimer.Invalid => "Expiry unavailable",
            _ => DescribeRemainingDuration(exception)
        };
    }

    private static string DescribeRemainingDuration(FirewallExceptionV3 exception)
    {
        var minutes = (int)exception.Timer;
        if (minutes <= 0)
            return "Expiry unavailable";
        var remaining = exception.CreationDate.AddMinutes(minutes) - DateTime.Now;
        if (remaining <= TimeSpan.Zero)
            return "Expired; awaiting service cleanup";
        return remaining.TotalHours >= 1
            ? $"Expires in {(int)Math.Ceiling(remaining.TotalHours)} h"
            : $"Expires in {(int)Math.Ceiling(remaining.TotalMinutes)} min";
    }

    public static (string Name, string SubjectType, string Details) DescribeSubject(ExceptionSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject switch
        {
            ExecutableSubject executable => (executable.ExecutableName, "Executable",
                PathMapper.Instance.ConvertPathIgnoreErrors(executable.ExecutablePath, PathFormat.Win32)),
            AppContainerSubject appContainer => (appContainer.DisplayName, "UWP app", $"{appContainer.PublisherId}, {appContainer.Publisher}"),
            GlobalSubject => ("All applications", "Global", string.Empty),
            _ => (subject.ToString() ?? string.Empty, subject.SubjectType.ToString(), string.Empty)
        };
    }

    public static string DescribePolicy(ExceptionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return policy switch
        {
            HardBlockPolicy => "Hard block",
            UnrestrictedPolicy unrestricted when unrestricted.LocalNetworkOnly => "Unrestricted, local network only",
            UnrestrictedPolicy => "Unrestricted",
            TcpUdpPolicy tcpUdp => DescribeTcpUdpPolicy(tcpUdp),
            RuleListPolicy ruleList => $"Rule list ({ruleList.Rules.Count})",
            _ => policy.PolicyType.ToString()
        };
    }

    private static string DescribeTcpUdpPolicy(TcpUdpPolicy policy)
    {
        var allowedParts = new List<string>();

        if (!string.IsNullOrWhiteSpace(policy.AllowedRemoteTcpConnectPorts) || !string.IsNullOrWhiteSpace(policy.AllowedLocalTcpListenerPorts))
            allowedParts.Add("TCP");

        if (!string.IsNullOrWhiteSpace(policy.AllowedRemoteUdpConnectPorts) || !string.IsNullOrWhiteSpace(policy.AllowedLocalUdpListenerPorts))
            allowedParts.Add("UDP");

        if (allowedParts.Count == 0)
            return "TCP/UDP";

        return string.Join("/", allowedParts);
    }
}

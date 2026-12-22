using Microsoft.Win32;
using ModernTinyWall.Models;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModernTinyWall.Services;

/// <summary>
/// Reads, without changing anything, the Windows Firewall Hyper-V policy that applies to WSL and whether WSL is set up for
/// the current user. The query only uses the NetSecurity Get commands; it is a fixed script with no user input.
/// </summary>
internal static class WslCoverageReader
{
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    // Only Get-* commands appear here; the script never sets, enables, disables, creates or removes anything.
    internal const string QueryScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
        $wsl = '{40E0AC32-46A5-438A-A0B2-2B479E8F2E90}'
        $r = [ordered]@{ Version = 1; Outcome = 'Failed'; Error = $null; FirewallService = 'Unknown'; WslCreator = $false; Setting = $null; Profiles = @(); Rules = $null }
        try { $r.FirewallService = [string](Get-Service -Name mpssvc).Status } catch { $r.FirewallService = 'Unknown' }
        if (-not (Get-Command -Name Get-NetFirewallHyperVVMSetting -ErrorAction SilentlyContinue)) { $r.Outcome = 'CmdletMissing' }
        else {
            try {
                $r.WslCreator = @(Get-NetFirewallHyperVVMCreator | Where-Object { [string]$_.VMCreatorId -eq $wsl }).Count -gt 0
                $s = @(Get-NetFirewallHyperVVMSetting -PolicyStore ActiveStore | Where-Object { [string]$_.Name -eq $wsl })
                if ($s.Count -gt 0) { $v = $s[0]; $r.Setting = [ordered]@{ Enabled = [string]$v.Enabled; DefaultInboundAction = [string]$v.DefaultInboundAction; DefaultOutboundAction = [string]$v.DefaultOutboundAction; LoopbackEnabled = [string]$v.LoopbackEnabled; AllowHostPolicyMerge = [string]$v.AllowHostPolicyMerge } }
                $r.Profiles = @(Get-NetFirewallHyperVProfile -PolicyStore ActiveStore | Where-Object { [string]$_.Name -eq $wsl } | ForEach-Object { [ordered]@{ Profile = [string]$_.Profile; Enabled = [string]$_.Enabled; DefaultInboundAction = [string]$_.DefaultInboundAction; DefaultOutboundAction = [string]$_.DefaultOutboundAction; AllowLocalFirewallRules = [string]$_.AllowLocalFirewallRules } })
                $rules = @(Get-NetFirewallHyperVRule -PolicyStore ActiveStore | Where-Object { $c = [string]$_.VMCreatorId; $c -eq $wsl -or $c -eq 'Any' })
                $on = @($rules | Where-Object { [string]$_.Enabled -eq 'True' })
                $r.Rules = [ordered]@{
                    Total = $rules.Count
                    Enabled = $on.Count
                    WslSpecific = @($rules | Where-Object { [string]$_.VMCreatorId -eq $wsl }).Count
                    InboundAllow = @($on | Where-Object { [string]$_.Direction -eq 'Inbound' -and [string]$_.Action -eq 'Allow' }).Count
                    InboundBlock = @($on | Where-Object { [string]$_.Direction -eq 'Inbound' -and [string]$_.Action -eq 'Block' }).Count
                    OutboundAllow = @($on | Where-Object { [string]$_.Direction -eq 'Outbound' -and [string]$_.Action -eq 'Allow' }).Count
                    OutboundBlock = @($on | Where-Object { [string]$_.Direction -eq 'Outbound' -and [string]$_.Action -eq 'Block' }).Count
                }
                $r.Outcome = 'Ok'
            } catch {
                $e = $_.Exception
                $code = ''
                try { $code = [string]$e.NativeErrorCode } catch { }
                if ($code -eq 'AccessDenied' -or $e -is [System.UnauthorizedAccessException] -or [string]$_.CategoryInfo.Category -eq 'PermissionDenied') { $r.Outcome = 'AccessDenied' } else { $r.Outcome = 'Failed' }
                $r.Error = [string]$e.Message
            }
        }
        $r | ConvertTo-Json -Compress -Depth 4
        """;

    public static Task<WslCoverageSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var wsl = ReadWslPresence();
        var query = await QueryHyperVFirewallAsync(cancellationToken).ConfigureAwait(false);
        return new WslCoverageSnapshot(DateTimeOffset.Now, Environment.OSVersion.Version.Build, ReadUpdateBuildRevision(), wsl, query);
    }, cancellationToken);

    internal static async Task<HyperVFirewallQuery> QueryHyperVFirewallAsync(CancellationToken cancellationToken)
    {
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powerShell))
            return HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.PowerShellUnavailable, null);

        var start = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Restricted", "-Command", QueryScript })
            start.ArgumentList.Add(argument);

        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null)
                return HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.PowerShellUnavailable, null);
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(QueryTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.TimedOut, null);
            }
            var result = HyperVFirewallQuery.Parse(await output.ConfigureAwait(false));
            if (result.Outcome == HyperVQueryOutcome.InvalidOutput && (await error.ConfigureAwait(false)).Trim() is { Length: > 0 } message)
                return result with { Error = message.Length <= 300 ? message : message[..297] + "..." };
            return result;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return HyperVFirewallQuery.Unavailable(HyperVQueryOutcome.PowerShellUnavailable, ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    Debug.WriteLine($"The Hyper-V firewall query could not be stopped: {ex}");
                }
                process.Dispose();
            }
        }
    }

    internal static WslPresence ReadWslPresence()
    {
        var distributions = -1;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            distributions = key is null ? 0 : key.GetSubKeyNames().Count(name => Guid.TryParse(name, out _));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Debug.WriteLine($"WSL registrations could not be read: {ex.Message}");
        }

        var programFiles = Environment.GetEnvironmentVariable("ProgramW6432") is { Length: > 0 } native
            ? native
            : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var storeWsl = File.Exists(Path.Combine(programFiles, "WSL", "wsl.exe"));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var config = string.IsNullOrEmpty(profile) ? WslConfigSettings.Missing : WslConfigReader.Read(Path.Combine(profile, ".wslconfig"));
        return new WslPresence(distributions, storeWsl, config);
    }

    private static int ReadUpdateBuildRevision()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("UBR") is int revision ? revision : 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }
}

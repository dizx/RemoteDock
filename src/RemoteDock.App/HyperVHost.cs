using System;
using System.Management;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Threading;
using RemoteDock.Core;

namespace RemoteDock.App;

internal static class HyperVHost
{
    internal static ConnectionProfile ForThisComputer(ConnectionProfile profile) =>
        profile.DirectGuestRdp && IsLocal(profile.Host) ? profile with { DirectGuestRdp = false } : profile;

    internal static string Target(ConnectionProfile profile)
    {
        if (profile.Kind != ConnectionKind.HyperV) return profile.Host;
        var vm = string.IsNullOrWhiteSpace(profile.VirtualMachineName)
            ? profile.VirtualMachineId.ToString() : profile.VirtualMachineName;
        string target = $"VM {vm} on {profile.Host}";
        return ForThisComputer(profile).DirectGuestRdp ? $"{target} · RDP to {profile.GuestHost}" : target;
    }

    internal static bool IsLocal(string host)
    {
        host = host.Trim();
        if (host == ".") return true;
        host = host.TrimEnd('.');
        if (host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            if (host.StartsWith(Environment.MachineName + ".", StringComparison.OrdinalIgnoreCase))
                return host.Equals($"{Environment.MachineName}.{IPGlobalProperties.GetIPGlobalProperties().DomainName}",
                    StringComparison.OrdinalIgnoreCase);
            if (IPAddress.TryParse(host, out var ip))
                return IPAddress.IsLoopback(ip) || NetworkInterface.GetAllNetworkInterfaces()
                    .Any(adapter => adapter.GetIPProperties().UnicastAddresses.Any(address => address.Address.Equals(ip)));
        }
        catch (NetworkInformationException) { }
        return false;
    }

    internal static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static void CheckEmptyInventory(ConnectionProfile profile, bool? hasManagementRole = null)
    {
        if (!IsLocal(profile.Host)) return;
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        bool allowed = hasManagementRole ?? (principal.IsInRole(WindowsBuiltInRole.Administrator) ||
            principal.IsInRole(new SecurityIdentifier("S-1-5-32-578")));
        if (!allowed) throw new HyperVElevationRequiredException();
    }

    internal static bool ShouldOfferElevation(ConnectionProfile profile, Exception error, bool? elevated = null) =>
        profile.Kind == ConnectionKind.HyperV && IsLocal(profile.Host) && !(elevated ?? IsElevated) &&
        (error is UnauthorizedAccessException || error is ManagementException { ErrorCode: ManagementStatus.AccessDenied } ||
         error.HResult == unchecked((int)0x80070005));

    internal static ManagementScope Connect(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        return Connect(CreateScope(profile), cancellationToken);
    }

    internal static ManagementScope Connect(ManagementScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Connect();
        cancellationToken.ThrowIfCancellationRequested();
        return scope;
    }

    internal static ManagementScope CreateScope(ConnectionProfile profile) =>
        CreateScope(profile, profile.Kind == ConnectionKind.HyperV && !IsLocal(profile.Host)
            ? CredentialStore.Read(CredentialStore.ProfileTarget(profile)) : null);

    internal static ManagementScope CreateScope(ConnectionProfile profile, SavedCredential? login)
    {
        bool local = IsLocal(profile.Host);
        var options = new ConnectionOptions
        {
            Authentication = AuthenticationLevel.PacketPrivacy,
            Impersonation = ImpersonationLevel.Impersonate,
            Timeout = TimeSpan.FromSeconds(15)
        };
        if (!local && login is not null)
        {
            options.Username = login.UserName;
            options.Password = login.Password;
        }
        return new ManagementScope($@"\\{(local ? "." : profile.Host)}\root\virtualization\v2", options);
    }
}

internal sealed class HyperVElevationRequiredException : UnauthorizedAccessException
{
    internal HyperVElevationRequiredException() : base("Local Hyper-V management requires administrator access or an active Hyper-V Administrators membership.") { }
}

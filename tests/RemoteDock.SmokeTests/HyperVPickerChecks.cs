using System;
using System.Threading.Tasks;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms.Integration;
using AxMSTSCLib;
using System.Windows;
using System.Windows.Controls;
using RemoteDock.App;
using RemoteDock.Core;

namespace RemoteDock.SmokeTests;

internal static class HyperVPickerChecks
{
    private static async Task CheckConsoleCredential(ConnectionProfile profile)
    {
        string target = CredentialStore.ProfileTarget(profile);
        Require(target != CredentialStore.ConnectionTarget(profile.Id) &&
            target != CredentialStore.ProfileTarget(profile with { Host = "other.invalid" }) &&
            target != CredentialStore.ProfileTarget(profile with { Port = 2180 }) &&
            target != CredentialStore.ProfileTarget(profile with { Id = Guid.NewGuid() }),
            "Console login was not isolated by connection, host and port.");
        using var session = new SessionView(profile, "", connectOnLoad: false);
        var window = new Window { Content = session, Width = 640, Height = 480 };
        try
        {
            CredentialStore.Write(target, @"HOST\console-test", "temporary-test-only");
            Require(HyperVHost.CreateScope(profile).Options.Username == @"HOST\console-test",
                "The initial management check ignored the saved host account.");
            Require(string.IsNullOrEmpty(HyperVHost.CreateScope(profile with { Port = 2180 }).Options.Username),
                "A changed endpoint reused the host account.");
            Require(string.IsNullOrEmpty(HyperVHost.CreateScope(profile with { Host = "localhost" },
                new SavedCredential("console-test", "temporary-test-only")).Options.Username),
                "Local WMI must always use the current Windows account.");
            var editor = new ConnectionEditor(profile);
            Require(editor.RememberPassword && editor.ConsoleUser == @"HOST\console-test" && editor.TakePassword() == "",
                "Saved account was not restored or password was copied into the editor.");
            editor.Close();
            window.Show();
            await Task.Delay(300);
            var client = ((WindowsFormsHost)session.Content).Child.Controls.OfType<AxMsRdpClient9NotSafeForScripting>().Single();
            Require(client.UserName == "console-test" && client.Domain == "HOST" && client.AdvancedSettings5.AuthenticationLevel == 2 &&
                client.AdvancedSettings7.PCB == profile.VirtualMachineId.ToString() && client.Connected == 0,
                $"Offline Hyper-V authentication setup failed. {session.Status}");
            var direct = profile with { DirectGuestRdp = true, GuestHost = "guest.invalid", GuestPort = 3391 };
            var guestTarget = CredentialStore.GuestTarget(direct)!;
            Require(guestTarget != target && guestTarget != CredentialStore.GuestTarget(direct with { GuestHost = "other.invalid" }) &&
                guestTarget != CredentialStore.GuestTarget(direct with { VirtualMachineId = Guid.NewGuid() }),
                "VM credentials must be bound to their own VM and endpoint.");
            try
            {
                CredentialStore.Write(guestTarget, "localadmin", "temporary-guest-only");
                session.Reconnect(direct);
                await Task.Delay(300);
                client = ((WindowsFormsHost)session.Content).Child.Controls.OfType<AxMsRdpClient9NotSafeForScripting>().Single();
                Require(client.Server == direct.GuestHost && client.AdvancedSettings2.RDPPort == direct.GuestPort &&
                    client.UserName == "localadmin" && string.IsNullOrEmpty(client.AdvancedSettings7.PCB) &&
                    client.AdvancedSettings5.AuthenticationLevel == 2 && session.SupportsMultiMonitor,
                    $"Direct RDP used the wrong endpoint, identity or transport. {session.Status}");
                CredentialStore.Delete(guestTarget);
                session.Reconnect(direct);
                await Task.Delay(300);
                client = ((WindowsFormsHost)session.Content).Child.Controls.OfType<AxMsRdpClient9NotSafeForScripting>().Single();
                Require(string.IsNullOrEmpty(client.UserName), "Missing VM login fell back to host credentials.");
                session.Reconnect(direct with { Host = "localhost" });
                await Task.Delay(300);
                client = ((WindowsFormsHost)session.Content).Child.Controls.OfType<AxMsRdpClient9NotSafeForScripting>().Single();
                Require(client.Server == "localhost" && string.IsNullOrEmpty(client.UserName) &&
                    client.AdvancedSettings7.PCB == profile.VirtualMachineId.ToString(), "Local profile used a remote transport.");
            }
            finally { CredentialStore.Delete(guestTarget); }
            Console.WriteLine("PASS: separate host and VM credentials, offline console, direct RDP and local reconnect.");
        }
        finally
        {
            CredentialStore.Delete(target);
            window.Close();
        }
    }

    private static async Task CheckGuestStartup()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var vm = new ConnectionProfile { Host = "host.invalid", Kind = ConnectionKind.HyperV, Port = 2179,
            VirtualMachineId = Guid.NewGuid(), DirectGuestRdp = true, GuestHost = "127.0.0.1", GuestPort = port };
        using var session = new SessionView(vm, "");
        var window = new Window { Content = session, Width = 640, Height = 480 };
        try
        {
            window.Show();
            await Task.Delay(350);
            Require(session.Status.Contains("Waiting for Remote Desktop"), "Direct RDP did not wait for guest startup.");
            using var online = new TcpListener(IPAddress.Loopback, port);
            online.Start();
            using var probe = await online.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(8));
            using var rdp = await online.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(8));
            Require(session.Status.Contains("Connecting to"), "Guest port opened but RDP did not start.");
            Console.WriteLine("PASS: delayed loopback guest readiness and native RDP connection.");
        }
        finally { window.Close(); }
    }

    internal static async Task Run()
    {
        await CheckGuestStartup();
        var fresh = new ConnectionEditor();
        Require(((TextBox)fresh.FindName("NameBox")).Text == "", "New connections must start with an empty name.");
        fresh.Close();
        var id = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var profile = new ConnectionProfile { Host = "host.invalid", Kind = ConnectionKind.HyperV, Port = 2179,
            VirtualMachineId = id, VirtualMachineName = "Old VM name", UserName = "ignored-host-user" };
        var local = new ConnectionEditor(profile with { Host = Environment.MachineName, DirectGuestRdp = true, GuestHost = "guest.invalid" });
        Require(((FrameworkElement)local.FindName("HostAuthenticationPanel")).Visibility == Visibility.Collapsed &&
            local.FindName("VmModePanel") is FrameworkElement { Visibility: Visibility.Collapsed } &&
            ((CheckBox)local.FindName("EnhancedBox")).Visibility == Visibility.Visible,
            "Local VM must keep console controls without remote host credentials or mode selection.");
        local.Close();
        var login = new ConnectionEditor(profile);
        try
        {
            var remember = (CheckBox)login.FindName("RememberConsoleLogin");
            Require(remember is { IsChecked: false }, "Missing opt-in Hyper-V console credentials.");
            var account = (TextBox)login.FindName("ConsoleAccount");
            Require(account.Text == "", "Legacy credentials were reused for the console.");
            remember.IsChecked = true;
            account.Text = @"HOST\operator";
            ((ComboBox)login.FindName("VmMode")).SelectedIndex = 1;
            ((TextBox)login.FindName("GuestHostBox")).Text = "desktop.invalid";
            ((CheckBox)login.FindName("RememberGuestLogin")).IsChecked = true;
            ((TextBox)login.FindName("GuestAccount")).Text = "localadmin";
            ((PasswordBox)login.FindName("GuestPassword")).Password = "guest-test";
            ((PasswordBox)login.FindName("ConsolePassword")).Password = "test-only";
            _ = login.Dispatcher.BeginInvoke(new Action(() =>
                ((Button)login.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            Require(login.ShowDialog() == true && login.Result is { UserName: "", DirectGuestRdp: true, GuestHost: "desktop.invalid" },
                "Console credentials must stay separate from connection settings.");
            var result = login.Result!;
            var file = Path.Combine(Path.GetTempPath(), $"RemoteDock-{Guid.NewGuid():N}", "connections.json");
            var main = new MainWindow(new ConnectionStore(file));
            var catalog = new ConnectionCatalog { Connections = [result] };
            string hostKey = CredentialStore.ProfileTarget(result);
            string guestKey = CredentialStore.GuestTarget(result)!;
            try
            {
                Require(main.SaveConnection(catalog, null, result, login), "Could not save two sign-ins.");
                Require(CredentialStore.Read(hostKey)?.Password == "test-only" && CredentialStore.Read(guestKey)?.Password == "guest-test",
                    "Host and guest credentials were mixed.");
                var json = File.ReadAllText(file);
                Require(!json.Contains("test-only") && !json.Contains("guest-test") && !json.Contains("localadmin"),
                    "Credentials leaked into the catalog.");
                var edit = new ConnectionEditor(result);
                ((CheckBox)edit.FindName("RememberGuestLogin")).IsChecked = false;
                Require(main.SaveConnection(catalog, result, result, edit) && CredentialStore.Read(guestKey) is null &&
                    CredentialStore.Read(hostKey)?.Password == "test-only", "Forgetting the VM password affected the host login.");
                edit.Close();
            }
            finally
            {
                CredentialStore.Delete(hostKey);
                CredentialStore.Delete(guestKey);
                main.Close();
                File.Delete(file);
            }
        }
        finally { login.Close(); }
        await CheckConsoleCredential(profile);
        var editor = new ConnectionEditor(profile);
        try
        {
            var name = (TextBox)editor.FindName("NameBox");
            name.Text = "";
            var picker = (ComboBox)editor.FindName("VmBox");
            var manual = (TextBox)editor.FindName("VmIdBox");
            var host = (TextBox)editor.FindName("HostBox");
            Require(((HyperVVirtualMachine)picker.SelectedItem).Name == "Old VM name", "The saved VM name was not displayed before discovery.");
            await editor.LoadVirtualMachinesAsync((request, token) =>
            {
                Require(request.Host == profile.Host && request.UsesWindowsHostAuthentication,
                    "VM discovery did not use the selected host's Windows authentication.");
                return Task.FromResult(new[] { new HyperVVirtualMachine(otherId, "Other VM", 3), new HyperVVirtualMachine(id, "Renamed VM", 2) });
            });
            Require(((HyperVVirtualMachine)picker.SelectedItem).Name == "Renamed VM", "Discovery did not match a renamed VM by GUID.");
            Require(((HyperVVirtualMachine)picker.SelectedItem).Label == "Renamed VM · Running", "The VM picker did not show its name and state.");
            picker.SelectedIndex = 0;
            Require(name.Text == "Other VM", "Automatic connection name still identifies the previous VM.");
            Require(manual.Text == otherId.ToString("D"), "Selecting a VM did not populate its ID.");
            await editor.LoadVirtualMachinesAsync((_, _) => Task.FromException<HyperVVirtualMachine[]>(new UnauthorizedAccessException()));
            Require(manual.Text == otherId.ToString("D") && ((Expander)editor.FindName("VmIdDetails")).IsExpanded,
                "Failed discovery lost the selected VM or hid manual entry.");

            var pending = new TaskCompletionSource<HyperVVirtualMachine[]>();
            var load = editor.LoadVirtualMachinesAsync((_, _) => pending.Task);
            host.Text = "other-host.invalid";
            pending.SetResult([new(id, "Wrong host VM", 2)]);
            await load;
            Require(picker.Items.Count == 0 && manual.Text == "", "An old host's discovery result survived a host change.");
            await editor.LoadVirtualMachinesAsync((_, _) => Task.FromResult(Array.Empty<HyperVVirtualMachine>()));
            Require(!picker.IsEnabled && manual.Text == "", "An empty host selected a VM.");
            name.Text = "Custom alias";
            manual.Text = id.ToString("D");
            _ = editor.Dispatcher.BeginInvoke(new Action(() => ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            Require(editor.ShowDialog() == true && editor.Result is { } result && result.VirtualMachineId == id && result.VirtualMachineName == "",
                "Manual VM entry retained a stale name or could not be saved.");
        }
        finally { editor.Close(); }

        var named = new ConnectionEditor(profile);
        try
        {
            await named.LoadVirtualMachinesAsync((_, _) => Task.FromResult(new[] { new HyperVVirtualMachine(id, "Current VM name", 32769) }));
            _ = named.Dispatcher.BeginInvoke(new Action(() => ((Button)named.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            Require(named.ShowDialog() == true && named.Result?.VirtualMachineName == "Current VM name" && named.Result.VirtualMachineId == id,
                "Selecting a VM did not save its friendly name with the stable ID.");
        }
        finally { named.Close(); }

        var closing = new ConnectionEditor(profile);
        var delayed = new TaskCompletionSource<HyperVVirtualMachine[]>();
        var outstanding = closing.LoadVirtualMachinesAsync((_, _) => delayed.Task);
        closing.Close();
        delayed.SetResult([new(otherId, "Too late", 2)]);
        await outstanding;
        Require(((TextBox)closing.FindName("VmIdBox")).Text == id.ToString("D"), "Closing the editor applied a late discovery result.");
        Console.WriteLine("PASS: Hyper-V VM name/state picker; rename matching; save/manual fallback; access failure; stale-host and closed-editor results ignored. Discovery was simulated.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RemoteDock.Core;

namespace RemoteDock.App;

public partial class ConnectionEditor : Window
{
    private readonly ConnectionProfile _original;
    private readonly ConnectionCatalog _catalog;
    private readonly ConnectionGroup? _group;
    private readonly bool _hasSavedPassword;
    private bool _loading = true;
    private Guid? _previousGroup;
    private CancellationTokenSource? _vmLoadCancellation;
    private int _vmLoadVersion;
    private bool _closed;
    private bool _selectingVm;
    private Guid? _guestVmId;
    private string _vmHost = "";
    private string? _autoName;
    private string _selectedVmName = "";
    public ConnectionProfile? Result { get; private set; }
    public ConnectionGroup? GroupResult { get; private set; }
    private readonly string? _savedConsoleAccount;
    private readonly string? _savedGuestAccount;
    private bool RemoteVm => IsConsole && !string.IsNullOrWhiteSpace(HostBox.Text) && !HyperVHost.IsLocal(HostBox.Text);
    private bool Direct => RemoteVm && VmMode.SelectedIndex == 1;
    internal bool RememberGuest => RemoteVm && RememberGuestLogin.IsChecked == true;
    internal string GuestUser => GuestAccount.Text.Trim();
    internal string TakeGuestPassword()
    {
        string password = GuestPassword.Password;
        GuestPassword.Clear();
        return password;
    }

    private bool IsConsole => _group is null && KindBox.SelectedIndex == (int)ConnectionKind.HyperV;
    public bool RememberPassword => IsConsole ? RemoteVm && RememberConsoleLogin.IsChecked == true : RememberPasswordBox.IsChecked == true;
    internal string ConsoleUser => ConsoleAccount.Text.Trim();

    public ConnectionEditor(ConnectionProfile? profile = null, ConnectionCatalog? catalog = null,
        Guid? defaultGroup = null, bool hasSavedPassword = false)
        : this(profile ?? new ConnectionProfile { Name = "", GroupId = defaultGroup,
            Inherit = defaultGroup is null ? InheritedSettings.None : InheritedSettings.All },
            catalog ?? new(), (ConnectionGroup?)null, hasSavedPassword) { }

    internal ConnectionEditor(ConnectionGroup group, ConnectionCatalog catalog, bool hasSavedPassword)
        : this(group.Defaults.Apply(catalog.GroupDefaults(group.ParentId)) with { Name = group.Name },
            catalog, group, hasSavedPassword) { }

    private ConnectionEditor(ConnectionProfile profile, ConnectionCatalog catalog, ConnectionGroup? group, bool hasSavedPassword)
    {
        _original = profile;
        _catalog = catalog;
        _group = group;
        _hasSavedPassword = hasSavedPassword;
        InitializeComponent();
        if (group is null && profile.Kind == ConnectionKind.HyperV && !HyperVHost.IsLocal(profile.Host))
        {
            if (CredentialStore.GuestTarget(profile) is string guestTarget)
            {
                _savedGuestAccount = CredentialStore.Read(guestTarget)?.UserName;
                GuestAccount.Text = _savedGuestAccount ?? "";
                RememberGuestLogin.IsChecked = _savedGuestAccount is not null;
                if (_savedGuestAccount is not null)
                    GuestHint.Text = "Leave the password blank to keep it. Uncheck to remove the saved VM sign-in.";
            }
            _savedConsoleAccount = CredentialStore.Read(CredentialStore.ProfileTarget(_catalog.Resolve(profile)))?.UserName;
            ConsoleAccount.Text = _savedConsoleAccount ?? "";
            RememberConsoleLogin.IsChecked = _savedConsoleAccount is not null;
            if (_savedConsoleAccount is not null)
                ConsoleHint.Text = "Leave the password blank to keep it. Uncheck to remove the saved sign-in.";
        }
        NameBox.Text = profile.Name;
        KindBox.SelectedIndex = (int)profile.Kind;
        HostBox.Text = group is null ? profile.Host : "";
        PortBox.TextChanged += (_, _) => ConsolePassword.Clear();
        PortBox.Text = profile.Port.ToString();
        _guestVmId = profile.VirtualMachineId;
        VmIdBox.Text = profile.VirtualMachineId?.ToString() ?? "";
        EnhancedBox.IsChecked = profile.EnhancedSession;
        VmMode.SelectedIndex = HyperVHost.ForThisComputer(profile).DirectGuestRdp ? 1 : 0;
        GuestHostBox.Text = profile.GuestHost;
        GuestPortBox.Text = profile.GuestPort.ToString();
        GuestHostBox.TextChanged += (_, _) => GuestPassword.Clear();
        GuestPortBox.TextChanged += (_, _) => GuestPassword.Clear();
        AdministrativeBox.IsChecked = profile.AdministrativeSession;
        UserBox.Text = profile.UserName;
        DomainBox.Text = profile.Domain;
        var scales = new List<ResolutionScale> { new(1, 4), new(1, 3), new(1, 2), new(2, 3), new(3, 4), new(1, 1) };
        if (!scales.Contains(profile.EffectiveScale)) scales.Add(profile.EffectiveScale);
        ScaleBox.ItemsSource = scales;
        var dpiChoices = new List<DpiChoice> { new(0, "Same as local PC") };
        dpiChoices.AddRange(new[] { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 }
            .Select(percent => new DpiChoice(percent, $"{percent}%")));
        DpiBox.ItemsSource = dpiChoices;
        SetDisplayFields(profile);
        ClipboardBox.IsChecked = profile.RedirectClipboard;
        KeysBox.IsChecked = profile.RedirectWindowsKeys;
        RememberPasswordBox.IsChecked = hasSavedPassword;
        PasswordHint.Text = hasSavedPassword
            ? "Password saved. Leave blank to keep it, or uncheck to remove it."
            : group is null ? "A saved password here overrides the group password. Passwords are kept outside the connection file."
            : "This password can be shared by connections in this group and its subgroups.";

        var choices = new List<GroupChoice> { new(null, group is null ? "No group" : "Top level") };
        choices.AddRange(catalog.Groups.Where(g => group is null || !catalog.IsDescendant(g.Id, group.Id))
            .Select(g => new GroupChoice(g.Id, catalog.GroupPath(g.Id))).OrderBy(g => g.Label));
        GroupBox.ItemsSource = choices;
        _previousGroup = group is null ? profile.GroupId : group.ParentId;
        GroupBox.SelectedItem = choices.FirstOrDefault(g => g.Id == _previousGroup) ?? choices[0];
        var inherit = profile.Inherit;
        if (group is not null)
        {
            Title = "Group settings";
            Heading.Text = "Connection group";
            SaveButton.Content = "Save group";
            GroupLabel.Text = "Parent group";
            TargetFields.Visibility = VmPanel.Visibility = Visibility.Collapsed;
            InheritUserBox.Content = "Use inherited user name";
            InheritDomainBox.Content = "Use inherited domain";
            InheritPasswordBox.Content = "Use parent password if none is saved here";
            InheritPortBox.Content = "Use inherited port (or connection's own port)";
            InheritDisplayBox.Content = "Use inherited display settings";
            InheritClipboardBox.Content = "Use inherited clipboard setting";
            InheritKeysBox.Content = "Use inherited keyboard setting";
            inherit = InheritedSettings.None;
            if (group.Defaults.UserName is null) inherit |= InheritedSettings.UserName;
            if (group.Defaults.Domain is null) inherit |= InheritedSettings.Domain;
            if (group.InheritPassword) inherit |= InheritedSettings.Password;
            if (group.Defaults.Port is null) inherit |= InheritedSettings.Port;
            if (group.Defaults.DisplayMode is null && group.Defaults.Scale is null && group.Defaults.RemoteDpiScalePercent is null && group.Defaults.DesktopWidth is null && group.Defaults.DesktopHeight is null)
                inherit |= InheritedSettings.Display;
            if (group.Defaults.RedirectClipboard is null) inherit |= InheritedSettings.Clipboard;
            if (group.Defaults.RedirectWindowsKeys is null) inherit |= InheritedSettings.WindowsKeys;
        }
        SetInheritance(inherit);
        _vmHost = profile.Host.Trim();
        if (profile.VirtualMachineId is { } vmId)
        {
            _selectedVmName = profile.VirtualMachineName;
            var savedVm = new HyperVVirtualMachine(vmId, string.IsNullOrEmpty(profile.VirtualMachineName) ? "Saved VM" : profile.VirtualMachineName, null);
            VmBox.ItemsSource = new[] { savedVm };
            VmBox.SelectedItem = savedVm;
            VmBox.IsEnabled = true;
        }
        _loading = false;
        UpdateVmFields();
        UpdateInheritedFields();
        Loaded += (_, _) => NameBox.Focus();
        Closed += (_, _) => { _closed = true; CancelVmLoad(); };
    }

    private Guid? SelectedGroup => (GroupBox.SelectedItem as GroupChoice)?.Id;
    private InheritedSettings Inheritance =>
        (InheritUserBox.IsChecked == true ? InheritedSettings.UserName : 0) |
        (InheritDomainBox.IsChecked == true ? InheritedSettings.Domain : 0) |
        (InheritPasswordBox.IsChecked == true ? InheritedSettings.Password : 0) |
        (InheritPortBox.IsChecked == true ? InheritedSettings.Port : 0) |
        (InheritDisplayBox.IsChecked == true ? InheritedSettings.Display : 0) |
        (InheritClipboardBox.IsChecked == true ? InheritedSettings.Clipboard : 0) |
        (InheritKeysBox.IsChecked == true ? InheritedSettings.WindowsKeys : 0);

    private void SetInheritance(InheritedSettings inherit)
    {
        InheritUserBox.IsChecked = inherit.HasFlag(InheritedSettings.UserName);
        InheritDomainBox.IsChecked = inherit.HasFlag(InheritedSettings.Domain);
        InheritPasswordBox.IsChecked = inherit.HasFlag(InheritedSettings.Password);
        InheritPortBox.IsChecked = inherit.HasFlag(InheritedSettings.Port);
        InheritDisplayBox.IsChecked = inherit.HasFlag(InheritedSettings.Display);
        InheritClipboardBox.IsChecked = inherit.HasFlag(InheritedSettings.Clipboard);
        InheritKeysBox.IsChecked = inherit.HasFlag(InheritedSettings.WindowsKeys);
    }

    private void Group_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (_group is null && _previousGroup is null && SelectedGroup is not null) SetInheritance(InheritedSettings.All);
        _previousGroup = SelectedGroup;
        UpdateInheritedFields();
    }

    private void Inheritance_Changed(object sender, RoutedEventArgs e) => UpdateInheritedFields();

    private void UpdateInheritedFields()
    {
        if (_loading) return;
        bool hyperV = _group is null && KindBox.SelectedIndex == 1;
        UserNameLabel.Text = hyperV ? "Hyper-V host user name (not the VM login)" : "User name (optional)";
        DomainLabel.Text = hyperV ? "Hyper-V host domain (optional)" : "Domain (optional)";
        RememberPasswordBox.Content = hyperV ? "Save Hyper-V host password in Windows Credential Manager" : "Save password in Windows Credential Manager";
        HostCredentialFields.Visibility = hyperV ? Visibility.Collapsed : Visibility.Visible;
        bool canInherit = _group is not null || SelectedGroup is not null;
        InheritUserBox.IsEnabled = InheritDomainBox.IsEnabled = InheritPasswordBox.IsEnabled = InheritPortBox.IsEnabled =
            InheritDisplayBox.IsEnabled = InheritClipboardBox.IsEnabled = InheritKeysBox.IsEnabled = canInherit;
        if (!canInherit) SetInheritance(InheritedSettings.None);
        var defaults = _group is not null ? _catalog.GroupDefaults(SelectedGroup) :
            _catalog.Resolve(_original with { GroupId = SelectedGroup, Inherit = InheritedSettings.All,
                Port = int.TryParse(PortBox.Text, out int port) ? port : _original.Port });
        var inherit = Inheritance;
        UserBox.IsEnabled = !inherit.HasFlag(InheritedSettings.UserName);
        DomainBox.IsEnabled = !inherit.HasFlag(InheritedSettings.Domain);
        PortBox.IsEnabled = !inherit.HasFlag(InheritedSettings.Port);
        DisplayFields.IsEnabled = !inherit.HasFlag(InheritedSettings.Display);
        ClipboardBox.IsEnabled = !inherit.HasFlag(InheritedSettings.Clipboard);
        KeysBox.IsEnabled = !inherit.HasFlag(InheritedSettings.WindowsKeys);
        if (!UserBox.IsEnabled) UserBox.Text = defaults.UserName;
        if (!DomainBox.IsEnabled) DomainBox.Text = defaults.Domain;
        if (!PortBox.IsEnabled) PortBox.Text = defaults.Port.ToString();
        if (!DisplayFields.IsEnabled) SetDisplayFields(defaults);
        if (!ClipboardBox.IsEnabled) ClipboardBox.IsChecked = defaults.RedirectClipboard;
        if (!KeysBox.IsEnabled) KeysBox.IsChecked = defaults.RedirectWindowsKeys;
        if (hyperV)
        {
            InheritUserBox.IsEnabled = InheritDomainBox.IsEnabled = InheritPasswordBox.IsEnabled = false;
            UserBox.IsEnabled = DomainBox.IsEnabled = false;
            RememberPasswordBox.IsEnabled = false;
        }
        else RememberPasswordBox.IsEnabled = true;
    }

    private void SetDisplayFields(ConnectionProfile profile)
    {
        DisplayBox.SelectedIndex = (int)profile.DisplayMode;
        var scales = (List<ResolutionScale>)ScaleBox.ItemsSource;
        if (!scales.Contains(profile.EffectiveScale))
        {
            scales.Add(profile.EffectiveScale);
            ScaleBox.Items.Refresh();
        }
        ScaleBox.SelectedItem = profile.EffectiveScale;
        var dpiChoices = (List<DpiChoice>)DpiBox.ItemsSource;
        if (!dpiChoices.Any(choice => choice.Percent == profile.RemoteDpiScalePercent))
        {
            dpiChoices.Add(new(profile.RemoteDpiScalePercent, $"{profile.RemoteDpiScalePercent}%"));
            DpiBox.Items.Refresh();
        }
        DpiBox.SelectedItem = dpiChoices.First(choice => choice.Percent == profile.RemoteDpiScalePercent);
        WidthBox.Text = profile.DesktopWidth.ToString();
        HeightBox.Text = profile.DesktopHeight.ToString();
    }

    private void VmMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) UpdateVmFields();
    }

    private void UpdateVmFields()
    {
        HostAuthenticationPanel.Visibility = VmModePanel.Visibility = RemoteVm ? Visibility.Visible : Visibility.Collapsed;
        GuestFields.Visibility = Direct ? Visibility.Visible : Visibility.Collapsed;
        EnhancedBox.Visibility = ConsoleDescription.Visibility = Direct ? Visibility.Collapsed : Visibility.Visible;
    }

    private int GuestPort()
    {
        if (!RemoteVm) return 3389;
        if (int.TryParse(GuestPortBox.Text, out int port) && port is >= 1 and <= 65535) return port;
        if (!Direct) return _original.GuestPort;
        throw new ArgumentException("Enter a valid VM Remote Desktop port.");
    }

    private void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VmPanel is null || PortBox is null || _group is not null) return;
        bool hyperV = KindBox.SelectedIndex == 1;
        VmPanel.Visibility = hyperV ? Visibility.Visible : Visibility.Collapsed;
        if (!_loading) UpdateVmFields();
        if (!_loading)
        {
            CancelVmLoad();
            UpdateInheritedFields();
        }
        if (string.IsNullOrEmpty(PortBox.Text) || PortBox.Text is "3389" or "2179") PortBox.Text = hyperV ? "2179" : "3389";
    }

    public string TakePassword()
    {
        var input = IsConsole ? ConsolePassword : PasswordInput;
        string value = input.Password;
        input.Clear();
        return value;
    }

    private void CancelVmLoad()
    {
        _vmLoadVersion++;
        _vmLoadCancellation?.Cancel();
        _vmLoadCancellation = null;
        LoadVmsButton.IsEnabled = true;
    }

    private void Host_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || string.Equals(_vmHost, HostBox.Text.Trim(), StringComparison.OrdinalIgnoreCase)) return;
        _vmHost = HostBox.Text.Trim();
        UpdateVmFields();
        ConsolePassword.Clear();
        GuestPassword.Clear();
        RememberConsoleLogin.IsChecked = RememberGuestLogin.IsChecked = false;
        GuestHostBox.Clear();
        VmMode.SelectedIndex = 0;
        CancelVmLoad();
        VmBox.ItemsSource = null;
        VmBox.IsEnabled = false;
        VmIdBox.Text = "";
        _selectedVmName = "";
        VmLoadStatus.Text = "Load VMs from this host, then select one by name.";
    }

    private void Vm_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || VmBox.SelectedItem is not HyperVVirtualMachine vm) return;
        _selectingVm = true;
        try
        {
            _selectedVmName = vm.Name;
            VmIdBox.Text = vm.Id.ToString("D");
            if (string.IsNullOrWhiteSpace(NameBox.Text) || NameBox.Text == _autoName)
                NameBox.Text = _autoName = vm.Name;
        }
        finally { _selectingVm = false; }
    }

    private void VmId_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        Guid? selected = Guid.TryParse(VmIdBox.Text, out var next) ? next : null;
        if (_guestVmId.HasValue && _guestVmId != selected)
        {
            GuestHostBox.Clear();
            GuestPassword.Clear();
            GuestAccount.Clear();
            GuestHint.Text = "";
            RememberGuestLogin.IsChecked = false;
        }
        _guestVmId = selected;
        if (_selectingVm) return;
        _selectedVmName = "";
        if (NameBox.Text == _autoName) NameBox.Clear();
        _autoName = null;
        VmBox.SelectedItem = null;
        if (Guid.TryParse(VmIdBox.Text, out var id))
            VmBox.SelectedItem = VmBox.Items.OfType<HyperVVirtualMachine>().FirstOrDefault(vm => vm.Id == id);
    }

    private async void LoadVms_Click(object sender, RoutedEventArgs e) => await LoadVirtualMachinesAsync();

    internal async Task LoadVirtualMachinesAsync(Func<ConnectionProfile, CancellationToken, Task<HyperVVirtualMachine[]>>? loader = null)
    {
        if (_closed || _group is not null || KindBox.SelectedIndex != 1) return;
        string host = HostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace) || host.IndexOfAny(['\\', '/']) >= 0)
        {
            VmLoadStatus.Text = "Enter a Hyper-V host name or IP address first.";
            return;
        }
        CancelVmLoad();
        int version = _vmLoadVersion;
        using var cancellation = new CancellationTokenSource();
        _vmLoadCancellation = cancellation;
        LoadVmsButton.IsEnabled = false;
        VmLoadStatus.Text = $"Loading VMs from {host}…";
        try
        {
            if (!int.TryParse(PortBox.Text, out int port) || port is < 1 or > 65535)
            {
                VmLoadStatus.Text = "Enter a valid console port before loading VMs.";
                return;
            }
            var profile = _original with { Host = host, Port = port, Kind = ConnectionKind.HyperV };
            SavedCredential? login = null;
            if (loader is null && RememberPassword && !HyperVHost.IsLocal(host))
            {
                login = ConsolePassword.Password.Length > 0
                    ? new SavedCredential(ConsoleUser, ConsolePassword.Password)
                    : CredentialStore.Read(CredentialStore.ProfileTarget(profile));
                if (login is null || ConsoleUser.Length == 0 || login.UserName != ConsoleUser)
                {
                    VmLoadStatus.Text = "Enter the host account and password before loading VMs.";
                    return;
                }
            }
            var machines = loader is null
                ? await HyperVVirtualMachines.LoadAsync(profile, login, cancellation.Token)
                : await loader(profile, cancellation.Token);
            if (_closed || version != _vmLoadVersion) return;
            Guid.TryParse(VmIdBox.Text, out var savedId);
            VmBox.ItemsSource = machines;
            VmBox.SelectedItem = machines.FirstOrDefault(vm => vm.Id == savedId);
            VmBox.IsEnabled = machines.Length > 0;
            VmLoadStatus.Text = machines.Length == 0 ? "No VMs are visible. Check the host and your Hyper-V permissions, or enter the ID manually."
                : savedId != Guid.Empty && VmBox.SelectedItem is null ? "The saved VM was not found on this host. Select a VM or check the manual ID."
                : $"{machines.Length} VM(s) loaded. Select a VM by name.";
            if (savedId != Guid.Empty && VmBox.SelectedItem is null) VmIdDetails.IsExpanded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (HyperVHost.ShouldOfferElevation(_original with { Host = host, Kind = ConnectionKind.HyperV }, ex))
        {
            if (_closed || version != _vmLoadVersion) return;
            VmLoadStatus.Text = "Administrator access is needed to load local Hyper-V virtual machines.";
            if (Owner is MainWindow main)
            {
                try { main.RequestElevation(CaptureHyperVDraft(), ElevationAction.LoadVirtualMachines, this); }
                catch (ArgumentException error) { VmLoadStatus.Text = error.Message; }
            }
        }
        catch (Exception ex)
        {
            if (_closed || version != _vmLoadVersion) return;
            VmLoadStatus.Text = $"Could not load VMs (0x{ex.HResult:X8}). Check Hyper-V host credentials and permissions; for a local host, try Run as administrator. Remote hosts also need WMI/DCOM access. You can still enter the ID manually.";
            VmIdDetails.IsExpanded = true;
        }
        finally
        {
            if (version == _vmLoadVersion)
            {
                _vmLoadCancellation = null;
                LoadVmsButton.IsEnabled = true;
            }
        }
    }

    internal ConnectionProfile CaptureHyperVDraft()
    {
        if (!int.TryParse(PortBox.Text, out int port) || !int.TryParse(WidthBox.Text, out int width) || !int.TryParse(HeightBox.Text, out int height))
            throw new ArgumentException("Enter whole numbers for port and resolution before restarting.");
        if (ScaleBox.SelectedItem is not ResolutionScale scale || DpiBox.SelectedItem is not DpiChoice dpi)
            throw new ArgumentException("Select display settings before restarting.");
        Guid? vmId = Guid.TryParse(VmIdBox.Text, out var id) ? id : null;
        if (!string.IsNullOrWhiteSpace(VmIdBox.Text) && vmId is null)
            throw new ArgumentException("Clear or correct the VM ID before restarting.");
        return _original with
        {
            Name = NameBox.Text.Trim(), Host = HostBox.Text.Trim(), Port = port, Kind = ConnectionKind.HyperV,
            GroupId = SelectedGroup, Inherit = Inheritance & ~InheritedSettings.SignIn,
            VirtualMachineId = vmId, VirtualMachineName = _selectedVmName,
            DirectGuestRdp = Direct, GuestHost = RemoteVm ? GuestHostBox.Text.Trim() : "", GuestPort = GuestPort(),
            EnhancedSession = EnhancedBox.IsChecked == true, AdministrativeSession = AdministrativeBox.IsChecked == true,
            UserName = "", Domain = "", DisplayMode = (DisplayMode)DisplayBox.SelectedIndex, Scale = scale,
            RemoteDpiScalePercent = dpi.Percent, DesktopWidth = width, DesktopHeight = height,
            RedirectClipboard = ClipboardBox.IsChecked == true, RedirectWindowsKeys = KeysBox.IsChecked == true
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(PortBox.Text, out int port) || !int.TryParse(WidthBox.Text, out int width) || !int.TryParse(HeightBox.Text, out int height))
                throw new ArgumentException("Port and resolution must be whole numbers.");
            if (ScaleBox.SelectedItem is not ResolutionScale scale) throw new ArgumentException("Select a resolution scale.");
            if (DpiBox.SelectedItem is not DpiChoice dpi) throw new ArgumentException("Select a remote DPI scale.");
            if (HostCredentialFields.Visibility == Visibility.Visible && RememberPassword && !_hasSavedPassword && PasswordInput.Password.Length == 0)
                throw new ArgumentException("Enter a password to save, or uncheck the saved-password option.");
            if (_group is not null)
            {
                var inherit = Inheritance;
                var result = _group with
                {
                    Name = NameBox.Text.Trim(), ParentId = SelectedGroup, InheritPassword = inherit.HasFlag(InheritedSettings.Password),
                    Defaults = new()
                    {
                        UserName = inherit.HasFlag(InheritedSettings.UserName) ? null : UserBox.Text.Trim(),
                        Domain = inherit.HasFlag(InheritedSettings.Domain) ? null : DomainBox.Text.Trim(),
                        Port = inherit.HasFlag(InheritedSettings.Port) ? null : port,
                        DisplayMode = inherit.HasFlag(InheritedSettings.Display) ? null : (DisplayMode)DisplayBox.SelectedIndex,
                        Scale = inherit.HasFlag(InheritedSettings.Display) ? null : scale,
                        RemoteDpiScalePercent = inherit.HasFlag(InheritedSettings.Display) ? null : dpi.Percent,
                        DesktopWidth = inherit.HasFlag(InheritedSettings.Display) ? null : width,
                        DesktopHeight = inherit.HasFlag(InheritedSettings.Display) ? null : height,
                        RedirectClipboard = inherit.HasFlag(InheritedSettings.Clipboard) ? null : ClipboardBox.IsChecked == true,
                        RedirectWindowsKeys = inherit.HasFlag(InheritedSettings.WindowsKeys) ? null : KeysBox.IsChecked == true
                    }
                };
                (_catalog with { Groups = _catalog.Groups.Where(g => g.Id != result.Id).Append(result).ToArray() }).Validate();
                GroupResult = result;
            }
            else
            {
                Guid? vmId = null;
                if (KindBox.SelectedIndex == 1)
                {
                    if (!Guid.TryParse(VmIdBox.Text, out var parsed)) throw new ArgumentException("Select a virtual machine, or enter a valid ID under Advanced.");
                    vmId = parsed;
                }
                var result = _original with
                {
                    Name = NameBox.Text.Trim(), Host = HostBox.Text.Trim(), Port = port,
                    GroupId = SelectedGroup, Inherit = vmId is null ? Inheritance : Inheritance & ~InheritedSettings.SignIn,
                    Kind = (ConnectionKind)KindBox.SelectedIndex, VirtualMachineId = vmId,
                    VirtualMachineName = vmId is null ? "" : _selectedVmName,
                    DirectGuestRdp = Direct, GuestHost = RemoteVm ? GuestHostBox.Text.Trim() : "", GuestPort = GuestPort(),
                    EnhancedSession = EnhancedBox.IsChecked == true,
                    AdministrativeSession = AdministrativeBox.IsChecked == true,
                    UserName = vmId is null ? UserBox.Text.Trim() : "", Domain = vmId is null ? DomainBox.Text.Trim() : "",
                    DisplayMode = (DisplayMode)DisplayBox.SelectedIndex, Scale = scale,
                    RemoteDpiScalePercent = dpi.Percent,
                    DesktopWidth = width, DesktopHeight = height,
                    RedirectClipboard = ClipboardBox.IsChecked == true, RedirectWindowsKeys = KeysBox.IsChecked == true
                };
                result.Validate();
                var effective = _catalog.Resolve(result);
                effective.Validate();
                if (IsConsole && RememberPassword)
                {
                    if (ConsoleUser.Length == 0)
                        throw new ArgumentException("Enter the Windows account used to access the Hyper-V host.");
                    bool unchanged = _savedConsoleAccount == ConsoleUser &&
                        CredentialStore.ProfileTarget(effective) == CredentialStore.ProfileTarget(_catalog.Resolve(_original));
                    if (!unchanged && ConsolePassword.Password.Length == 0)
                        throw new ArgumentException("Enter the host password to save this host sign-in.");
                }
                if (RememberGuest)
                {
                    bool unchanged = GuestUser == _savedGuestAccount &&
                        CredentialStore.GuestTarget(result) == CredentialStore.GuestTarget(_original);
                    if (GuestUser.Length == 0 || CredentialStore.GuestTarget(result) is null ||
                        (!unchanged && GuestPassword.Password.Length == 0))
                        throw new ArgumentException("Select Direct RDP and enter the VM address, account and password to save the VM sign-in.");
                }
                Result = result;
            }
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { ErrorText.Text = ex.Message; }
    }

    private sealed record GroupChoice(Guid? Id, string Label);
    private sealed record DpiChoice(int Percent, string Label);
}

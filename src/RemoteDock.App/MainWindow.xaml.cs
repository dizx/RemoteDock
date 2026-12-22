using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RemoteDock.Core;

namespace RemoteDock.App;

public partial class MainWindow : Window
{
    private readonly ConnectionStore _store;
    private readonly SessionStore? _sessionStore;
    private bool _sessionStateReady;
    private bool _restoringSessions;
    private readonly List<Guid> _pendingRestoreIds = [];
    private bool _closing;
    private ConnectionCatalog _catalog = new();
    private readonly DispatcherTimer _sidebarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer _sidebarShowTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private bool _storeReadable = true;
    private bool _focusMode;
    private bool _fullScreen;
    private WindowState _previousState;
    private SessionView? ActiveSession => (Tabs.SelectedItem as ListBoxItem)?.Tag as SessionView;
    private object? SelectedEntry => (ConnectionsList.SelectedItem as TreeViewItem)?.Tag;
    private Guid? SelectedGroupId => SelectedEntry switch { ConnectionGroup g => g.Id, ConnectionProfile p => p.GroupId, _ => null };

    public MainWindow() : this((ElevationRetry?)null) { }

    internal MainWindow(ElevationRetry? retry) : this(new ConnectionStore(Path.Combine(retry?.DataDirectory ?? App.DataDirectory, "connections.json")),
        new SessionStore(Path.Combine(retry?.DataDirectory ?? App.DataDirectory, "sessions.json")), retry) { }

    internal MainWindow(ConnectionStore store, SessionStore? sessionStore = null, ElevationRetry? retry = null)
    {
        _store = store;
        _sessionStore = sessionStore;
        _elevationRetry = retry;
        InitializeComponent();
        _fullscreenReveal.Tick += RevealFullscreenControls;
        StateChanged += (_, _) => ScheduleFocusCaptionLayout();
        SizeChanged += (_, _) => ScheduleFocusCaptionLayout();
        DpiChanged += (_, _) => ScheduleFocusCaptionLayout();
        AddVmMenuItems(VmControlsButton.ContextMenu, () => ActiveSession?.Profile);
        AddVmMenuItems(ConnectionsList.ContextMenu, () => SelectedEntry as ConnectionProfile, 2);
        _sidebarHideTimer.Tick += HideSidebarAfterDelay;
        _sidebarShowTimer.Tick += ShowSidebarAfterDelay;
        try { _catalog = _store.LoadCatalog(); }
        catch (Exception ex)
        {
            _storeReadable = false;
            SetStatusText($"Connections could not be loaded: {ex.Message}");
            Loaded += (_, _) => MessageDialog.ShowMessage(this,
                $"The connection file could not be read and has been preserved.\n\n{ex.Message}\n\n{_store.DirectoryPath}",
                "Connection file", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        AutoHideBox.IsChecked = _catalog.AutoHideConnections;
        _fullscreenReveal.Tick += RevealFullscreenControls;
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) _lastNonMinimizedState = WindowState; };
        RestoreWindowPlacement();
        RefreshConnections();
        UpdateSidebarLayout();
        ContentRendered += RestorePreviousConnections;
        Closed += (_, _) => CloseMultiMonitorToolbar();
    }

    private async void RestorePreviousConnections(object? sender, EventArgs e)
    {
        ContentRendered -= RestorePreviousConnections;
        if (_sessionStore is null || !_storeReadable || _closing) return;
        try
        {
            var profiles = _catalog.Connections.ToDictionary(p => p.Id);
            var previous = _sessionStore.Load().Where(profiles.ContainsKey)
                .Where(id => id != _elevationRetry?.Profile.Id || _elevationRetry?.Action == ElevationAction.LoadVirtualMachines)
                .Select(id => profiles[id]).ToArray();
            _sessionStateReady = true;
            if (previous.Length == 0 && _elevationRetry is null) return;

            _restoringSessions = true;
            string names = string.Join(Environment.NewLine, previous.Select(p => p.Name));
            var answer = _elevationRetry is not null ? MessageBoxResult.Yes : MessageDialog.ShowMessage(this,
                $"Reopen the connections from your previous session?\n\n{names}",
                "Restore previous connections", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                _pendingRestoreIds.AddRange(previous.Select(profile => profile.Id));
                foreach (var profile in previous)
                {
                    if (_closing || _closeRequested) break;
                    await ConnectAsync(profile);
                    _pendingRestoreIds.Remove(profile.Id);
                }
            }
            if (_elevationRetry is not null && !_closing) await RetryElevatedActionAsync(_elevationRetry);
            _restoringSessions = false;
            SaveOpenSessions();
        }
        catch (Exception ex)
        {
            _sessionStateReady = true;
            SetStatusText($"Previous connections could not be restored: {ex.Message}");
        }
        finally
        {
            _pendingRestoreIds.Clear();
            _restoringSessions = false;
        }
    }

    private void SaveOpenSessions()
    {
        if (_sessionStore is null || !_sessionStateReady || _restoringSessions || _closing) return;
        try
        {
            var knownIds = _catalog.Connections.Select(p => p.Id).ToHashSet();
            _sessionStore.Save(Tabs.Items.Cast<ListBoxItem>().Select(t => ((SessionView)t.Tag).Profile.Id).Where(knownIds.Contains));
        }
        catch (Exception ex)
        {
            SetStatusText($"Open connections could not be remembered: {ex.Message}");
        }
    }

    private static Guid? EntryId(object? entry) => entry switch { ConnectionProfile p => p.Id, ConnectionGroup g => g.Id, _ => null };

    private void RefreshConnections(Guid? selectedId = null)
    {
        if (ConnectionsList is null) return;
        selectedId ??= EntryId(SelectedEntry);
        var expanded = TreeItems(ConnectionsList.Items).Where(i => i.Tag is ConnectionGroup)
            .ToDictionary(i => ((ConnectionGroup)i.Tag).Id, i => i.IsExpanded);
        string search = SearchBox.Text.Trim();
        bool Matches(string value) => value.Contains(search, StringComparison.OrdinalIgnoreCase);

        List<TreeViewItem> Build(Guid? parent, bool includeAll)
        {
            var items = new List<TreeViewItem>();
            foreach (var group in _catalog.OrderedGroups(parent))
            {
                bool groupMatch = includeAll || Matches(group.Name);
                var children = Build(group.Id, groupMatch);
                if (!groupMatch && children.Count == 0) continue;
                var item = new TreeViewItem { Header = group.Name, Tag = group, Foreground = ConnectionsList.Foreground,
                    Style = (Style)FindResource("CompactTreeItemStyle"),
                    IsExpanded = search.Length > 0 || !expanded.TryGetValue(group.Id, out bool wasExpanded) || wasExpanded,
                    Margin = new Thickness(0, 2, 0, 2) };
                foreach (var child in children) item.Items.Add(child);
                items.Add(item);
            }
            foreach (var profile in _catalog.OrderedConnections(parent).Where(p => includeAll || Matches(p.Name) || Matches(p.Host) || Matches(p.VirtualMachineName)))
            {
                var header = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
                header.Children.Add(new TextBlock { Text = profile.Name, FontWeight = FontWeights.SemiBold });
                header.Children.Add(new TextBlock { Text = HyperVHost.Target(profile), FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(145, 165, 187)) });
                var item = new TreeViewItem { Header = header, Tag = profile, ToolTip = HyperVHost.Target(profile), Foreground = ConnectionsList.Foreground,
                    Style = (Style)FindResource("ConnectionTreeItemStyle") };
                System.Windows.Automation.AutomationProperties.SetName(item, profile.Name);
                items.Add(item);
            }
            return items;
        }

        ConnectionsList.Items.Clear();
        foreach (var item in Build(null, search.Length == 0)) ConnectionsList.Items.Add(item);
        var selected = TreeItems(ConnectionsList.Items).FirstOrDefault(i => EntryId(i.Tag) == selectedId);
        if (selected is not null) selected.IsSelected = true;
        UpdateSortButton();
        UpdateWelcome();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var order = _catalog.SortOrder == ConnectionSortOrder.Alphabetical ? ConnectionSortOrder.LastConnected : ConnectionSortOrder.Alphabetical;
        if (SaveCatalog(_catalog with { SortOrder = order })) RefreshConnections();
    }

    private void UpdateSortButton()
    {
        bool recent = _catalog.SortOrder == ConnectionSortOrder.LastConnected;
        AlphabeticalSortIcon.Visibility = recent ? Visibility.Collapsed : Visibility.Visible;
        RecentSortIcon.Visibility = recent ? Visibility.Visible : Visibility.Collapsed;
        SortButton.ToolTip = recent ? "Sorted by last connected · Click for alphabetical" : "Sorted alphabetically · Click for last connected";
        System.Windows.Automation.AutomationProperties.SetName(SortButton,
            recent ? "Sort connections: last connected" : "Sort connections: alphabetical");
    }

    private static IEnumerable<TreeViewItem> TreeItems(ItemCollection items)
    {
        foreach (TreeViewItem item in items)
        {
            yield return item;
            foreach (var child in TreeItems(item.Items)) yield return child;
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => RefreshConnections();
    private void Connection_Selected(object sender, RoutedPropertyChangedEventArgs<object> e) => UpdateWelcome();
    private void New_Click(object sender, RoutedEventArgs e) => EditConnection(null);
    private void NewGroup_Click(object sender, RoutedEventArgs e) => EditGroup(new() { ParentId = SelectedGroupId });
    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntry is ConnectionProfile profile) EditConnection(profile);
        else if (SelectedEntry is ConnectionGroup group) EditGroup(group);
    }

    private void EditConnection(ConnectionProfile? existing, bool loadVirtualMachines = false)
    {
        try
        {
            bool hasPassword = existing is { Kind: ConnectionKind.Rdp } && CredentialStore.Read(CredentialStore.ConnectionTarget(existing.Id)) is not null;
            var editor = new ConnectionEditor(existing, _catalog, SelectedGroupId, hasPassword) { Owner = this };
            if (loadVirtualMachines) editor.ContentRendered += async (_, _) => await editor.LoadVirtualMachinesAsync();
            if (editor.ShowDialog() != true || editor.Result is not { } profile) return;
            var updated = _catalog with { Connections = _catalog.Connections.Where(p => p.Id != profile.Id).Append(profile).ToArray() };
            if (!SaveConnection(updated, existing, profile, editor)) return;
            RefreshConnections(profile.Id);
            SetStatusText("Connection saved. Reconnect to apply updated settings.");
        }
        catch (Exception ex) { ShowError(ex, "Connection settings"); }
    }

    private void EditGroup(ConnectionGroup group)
    {
        try
        {
            bool hasPassword = CredentialStore.Read(CredentialStore.GroupTarget(group.Id)) is not null;
            var editor = new ConnectionEditor(group, _catalog, hasPassword) { Owner = this };
            if (editor.ShowDialog() != true || editor.GroupResult is not { } result) return;
            var updated = _catalog with { Groups = _catalog.Groups.Where(g => g.Id != result.Id).Append(result).ToArray() };
            if (!SaveCatalog(updated, CredentialStore.GroupTarget(result.Id), editor.RememberPassword, editor.TakePassword(), updated.GroupDefaults(result.Id).UserName)) return;
            RefreshConnections(result.Id);
            SetStatusText("Group saved. Its inherited settings apply when connections are opened or reconnected.");
        }
        catch (Exception ex) { ShowError(ex, "Group settings"); }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportDialog { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } imported) return;
        if (!CommitImport(imported)) return;
        RefreshConnections(imported.Connections.FirstOrDefault()?.Id);
        int passwords = imported.Passwords.Count(p => !string.IsNullOrEmpty(p.Password) || p.WindowsProtected is not null);
        SetStatusText($"Imported {imported.Connections.Length} connections, {imported.Groups.Length} groups and {passwords} passwords. Skipped {imported.SkippedCount} items.");
        if (imported.Warnings.Count > 0) MessageDialog.ShowMessage(this, string.Join(Environment.NewLine, imported.Warnings.Distinct()), "Import notes");
    }

    internal bool CommitImport(ConnectionImport imported)
    {
        var previous = new Dictionary<string, SavedCredential?>();
        var changed = new List<string>();
        try
        {
            if (!_storeReadable) throw new IOException("Repair the existing connection file before importing.");
            var catalog = imported.MergeInto(_catalog);
            foreach (var item in imported.Passwords)
            {
                string target = item.IsGroup ? CredentialStore.GroupTarget(item.OwnerId) : CredentialStore.ConnectionTarget(item.OwnerId);
                string? password = item.WindowsProtected is null ? item.Password : WindowsDataProtection.UnprotectRdpPassword(item.WindowsProtected);
                previous.TryAdd(target, CredentialStore.Read(target));
                if (string.IsNullOrEmpty(password)) CredentialStore.Delete(target);
                else
                {
                    string userName = item.IsGroup ? catalog.GroupDefaults(item.OwnerId).UserName
                        : catalog.Resolve(catalog.Connections.Single(p => p.Id == item.OwnerId)).UserName;
                    CredentialStore.Write(target, userName, password);
                }
                changed.Add(target);
            }
            _store.SaveCatalog(catalog);
            _catalog = catalog;
            return true;
        }
        catch (Exception ex)
        {
            foreach (string target in changed.Distinct().Reverse())
            {
                try
                {
                    if (previous[target] is { } saved) CredentialStore.Write(target, saved.UserName, saved.Password);
                    else CredentialStore.Delete(target);
                }
                catch (Exception rollback) { ex = new AggregateException("Import failed and a previous credential could not be restored.", ex, rollback); }
            }
            ShowError(ex, "Cannot import connections");
            return false;
        }
    }

    private readonly record struct LoginChange(string? Target, bool Remember, string Password, string User, string? Previous);

    internal bool SaveConnection(ConnectionCatalog updated, ConnectionProfile? existing, ConnectionProfile profile, ConnectionEditor editor)
    {
        var effective = updated.Resolve(profile);
        var original = existing is null ? null : _catalog.Resolve(existing);
        return SaveCatalog(updated,
            new LoginChange(CredentialStore.ProfileTarget(effective), editor.RememberPassword, editor.TakePassword(),
                profile.Kind == ConnectionKind.HyperV ? editor.ConsoleUser : effective.UserName,
                original is null ? null : CredentialStore.ProfileTarget(original)),
            new LoginChange(CredentialStore.GuestTarget(effective), editor.RememberGuest, editor.TakeGuestPassword(),
                editor.GuestUser, original is null ? null : CredentialStore.GuestTarget(original)));
    }

    private bool SaveCatalog(ConnectionCatalog catalog, string? target, bool? remember, string? password = null, string userName = "") =>
        SaveCatalog(catalog, new LoginChange(target, remember == true, password ?? "", userName, null));

    private bool SaveCatalog(ConnectionCatalog catalog, params LoginChange[] changes)
    {
        var previous = new Dictionary<string, SavedCredential?>();
        void Remove(string target)
        {
            previous[target] = CredentialStore.Read(target);
            CredentialStore.Delete(target);
        }
        try
        {
            if (!_storeReadable) throw new IOException("Repair the existing connection file before saving changes.");
            catalog.Validate();
            foreach (var change in changes)
            {
                if (change.Previous is string old && old != change.Target) Remove(old);
                if (change.Target is not string target) continue;
                if (!change.Remember) Remove(target);
                else if (change.Password.Length > 0)
                {
                    previous[target] = CredentialStore.Read(target);
                    CredentialStore.Write(target, change.User, change.Password);
                }
            }
            _store.SaveCatalog(catalog);
            _catalog = catalog;
            return true;
        }
        catch (Exception ex)
        {
            foreach (var entry in previous.Reverse())
            {
                try
                {
                    if (entry.Value is null) CredentialStore.Delete(entry.Key);
                    else CredentialStore.Write(entry.Key, entry.Value.UserName, entry.Value.Password);
                }
                catch (Exception rollback) { ex = new AggregateException("Saving failed and the previous credential could not be restored.", ex, rollback); }
            }
            ShowError(ex, "Cannot save connections");
            return false;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntry is ConnectionProfile profile)
        {
            if (MessageDialog.ShowMessage(this, $"Delete saved connection '{profile.Name}' and its saved password?", "Delete connection",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (SaveCatalog(_catalog with { Connections = _catalog.Connections.Where(p => p.Id != profile.Id).ToArray() },
                new LoginChange(CredentialStore.ProfileTarget(_catalog.Resolve(profile)), false, "", "", null),
                new LoginChange(CredentialStore.GuestTarget(profile), false, "", "", null))) RefreshConnections();
        }
        else if (SelectedEntry is ConnectionGroup group)
        {
            if (_catalog.Connections.Any(p => p.GroupId == group.Id) || _catalog.Groups.Any(g => g.ParentId == group.Id))
            {
                MessageDialog.ShowMessage(this, "Move this group's connections and subgroups before deleting it.", "Group is not empty");
                return;
            }
            if (MessageDialog.ShowMessage(this, $"Delete group '{group.Name}' and its shared password?", "Delete group", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            if (SaveCatalog(_catalog with { Groups = _catalog.Groups.Where(g => g.Id != group.Id).ToArray() }, CredentialStore.GroupTarget(group.Id), false)) RefreshConnections();
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e) { if (SelectedEntry is ConnectionProfile profile) await ConnectAsync(profile); }
    private async void ConnectAs_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntry is not ConnectionProfile profile) return;
        if (profile.Kind == ConnectionKind.HyperV) EditConnection(profile);
        else await ConnectAsync(profile, prompt: true);
    }

    private static TreeViewItem? ItemUnderPointer(DependencyObject? element)
    {
        while (element is not null && element is not TreeViewItem)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : (element as FrameworkContentElement)?.Parent;
        return element as TreeViewItem;
    }

    private void Connection_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnderPointer(e.OriginalSource as DependencyObject) is { } item) { item.IsSelected = true; item.Focus(); }
    }

    private async void Connection_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnderPointer(e.OriginalSource as DependencyObject)?.Tag is ConnectionProfile profile) { e.Handled = true; await ConnectAsync(profile); }
    }

    private async void Connection_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedEntry is ConnectionProfile profile) { e.Handled = true; await ConnectAsync(profile); }
        else if (e.Key == Key.F2) { e.Handled = true; Edit_Click(sender, e); }
    }

    private SavedCredential? FindCredential(ConnectionProfile profile)
    {
        if (profile.UsesWindowsHostAuthentication) return null;
        var credential = CredentialStore.Read(CredentialStore.ConnectionTarget(profile.Id));
        if (credential is not null || !profile.Inherit.HasFlag(InheritedSettings.Password)) return credential;
        foreach (var group in _catalog.GroupChain(profile.GroupId).Reverse())
        {
            credential = CredentialStore.Read(CredentialStore.GroupTarget(group.Id));
            if (credential is not null) return credential;
            if (!group.InheritPassword) break;
        }
        return null;
    }

    internal async Task ConnectAsync(ConnectionProfile profile, bool prompt = false)
    {
        if (!TryBeginVmOperation(profile)) return;
        SessionView? pending = null;
        try
        {
            var effective = HyperVHost.ForThisComputer(_catalog.Resolve(profile));
            if (ActivateExistingSession(effective) is { } existing)
            {
                if (effective.Kind == ConnectionKind.HyperV && (existing.ConnectsToHost || existing.IsAwaitingConnection) && existing.IsDisconnected)
                {
                    pending = existing;
                    if (await VmActions.PrepareConnectAsync(effective, ConfirmVmAction, () => _closeRequested,
                        existing.ReportOperation) && !_closeRequested && SessionSurface.Children.Contains(existing))
                        existing.Reconnect(effective);
                }
                return;
            }
            var saved = FindCredential(effective);
            string password = saved?.Password ?? "";
            if (!effective.UsesWindowsHostAuthentication && (prompt || (saved is null && !string.IsNullOrWhiteSpace(effective.UserName))))
            {
                var credentials = new CredentialsDialog(effective) { Owner = this };
                if (credentials.ShowDialog() != true) return;
                password = credentials.TakePassword();
                bool identityChanged = credentials.UserName != effective.UserName || credentials.Domain != effective.Domain;
                var updatedProfile = identityChanged ? profile with { UserName = credentials.UserName, Domain = credentials.Domain,
                    Inherit = profile.Inherit & ~InheritedSettings.SignIn } : profile;
                if (identityChanged || credentials.RememberPassword)
                {
                    var updated = _catalog with { Connections = _catalog.Connections.Select(p => p.Id == profile.Id ? updatedProfile : p).ToArray() };
                    if (!SaveCatalog(updated, credentials.RememberPassword ? CredentialStore.ConnectionTarget(profile.Id) : null,
                        credentials.RememberPassword ? true : null, password, credentials.UserName)) return;
                    RefreshConnections(profile.Id);
                }
                effective = _catalog.Resolve(updatedProfile);
            }
            if (effective.Kind == ConnectionKind.HyperV)
            {
                pending = AddSession(effective, password, deferConnect: true);
                if (!await VmActions.PrepareConnectAsync(effective, ConfirmVmAction, () => _closeRequested, pending.ReportOperation))
                {
                    if (!_closeRequested) CloseSession(pending);
                    return;
                }
                if (!_closeRequested) pending.BeginConnection();
            }
            else AddSession(effective, password);
        }
        catch (Exception ex) when (HyperVHost.ShouldOfferElevation(profile, ex))
        {
            pending?.FinishOperation("Administrator access is needed for local Hyper-V management.");
            RequestElevation(profile, ElevationAction.Connect);
        }
        catch (Exception ex)
        {
            if (pending is not null) pending.FinishOperation($"Cannot connect: {ex.Message}");
            else ShowError(ex, "Cannot connect");
        }
        finally { pending?.FinishOperation(); EndVmOperation(profile); }
    }

    internal Func<ConnectionProfile, string, bool, bool, SessionView> SessionFactory { get; set; } =
        (profile, password, connect, deferConnect) => new(profile, password, connect, deferConnect);

    internal SessionView AddSession(ConnectionProfile profile, string password, bool connect = true, bool deferConnect = false)
    {
        profile = HyperVHost.ForThisComputer(profile);
        if (ActivateExistingSession(profile) is { } existing) return existing;
        var session = SessionFactory(profile, password, connect, deferConnect);
        session.SetMultiMonitor(_multiMonitor, reconnect: false);
        session.StatusChanged += Session_StatusChanged;
        session.ConnectionEstablished += Session_ConnectionEstablished;
        session.RemoteSessionEnded += Session_RemoteSessionEnded;
        session.LeaveMultiMonitorRequested += Session_LeaveMultiMonitorRequested;
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock { Text = profile.Name.ReplaceLineEndings(" "), TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200, ToolTip = profile.Kind == ConnectionKind.HyperV ? HyperVHost.Target(profile) : profile.Name,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 6, 0) });
        var close = new Button { Content = "×", Width = 20, Height = 20, Padding = new Thickness(0), Margin = new Thickness(0), ToolTip = "Close and disconnect session" };
        close.Click += async (_, e) => { e.Handled = true; await RequestCloseSessionAsync(session); };
        header.Children.Add(close);
        var tab = new ListBoxItem { Content = header, Tag = session, Padding = new Thickness(3, 2, 3, 2), ToolTip = HyperVHost.Target(profile), ContextMenu = new ContextMenu() };
        var edit = new MenuItem { Header = "Edit connection", Icon = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE70F" } };
        edit.Click += (_, _) => { if (_catalog.Connections.FirstOrDefault(p => p.Id == session.Profile.Id) is { } saved) EditConnection(saved); };
        tab.ContextMenu.Items.Add(edit);
        AddVmMenuItems(tab.ContextMenu, () => session.Profile);
        var focusButton = new Button { Tag = tab, Style = (Style)FindResource("FocusSessionButton") };
        focusButton.Click += FocusSession_Click;
        focusButton.MouseDoubleClick += FocusSession_MouseDoubleClick;
        focusButton.ToolTip = "Double-click to reconnect";
        FocusSessionButtons.Children.Add(focusButton);
        SessionSurface.Children.Add(session);
        Tabs.Items.Add(tab);
        Tabs.SelectedItem = tab;
        UpdateWelcome();
        SaveOpenSessions();
        return session;
    }

    private SessionView? ActivateExistingSession(ConnectionProfile profile, SessionView? except = null)
    {
        var tab = Tabs.Items.Cast<ListBoxItem>().FirstOrDefault(t =>
        {
            var session = (SessionView)t.Tag;
            var open = session.Profile;
            return session != except && open.Kind == profile.Kind && open.Port == profile.Port &&
                string.Equals(open.Host.Trim().TrimEnd('.'), profile.Host.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase) &&
                (profile.Kind != ConnectionKind.HyperV || open.VirtualMachineId == profile.VirtualMachineId);
        });
        if (tab is null) return null;
        Tabs.SelectedItem = tab;
        Tabs.ScrollIntoView(tab);
        var existing = (SessionView)tab.Tag;
        existing.Activate();
        return existing;
    }

    private void Tab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SessionSurface is null) return;
        if (!_closing)
        {
            if (_multiMonitor && ActiveSession is null && Tabs.Items.Count > 0)
            {
                Tabs.SelectedIndex = 0;
                return;
            }
            if (_multiMonitor && ActiveSession is not { SupportsMultiMonitor: true }) SetMultiMonitor(false);
            ActiveSession?.SetMultiMonitor(_multiMonitor);
        }
        foreach (var session in SessionSurface.Children.OfType<SessionView>()) session.Visibility = session == ActiveSession ? Visibility.Visible : Visibility.Collapsed;
        ActiveSession?.Activate();
        UpdateStatus();
        RevealFocusSession();
    }

    private void Session_StatusChanged(object? sender, EventArgs e) => UpdateStatus();
    private void Session_RemoteSessionEnded(object? sender, EventArgs e)
    {
        if (sender is SessionView session) CloseSession(session);
    }
    private void Session_ConnectionEstablished(object? sender, EventArgs e)
    {
        if (!_storeReadable || sender is not SessionView session || !_catalog.Connections.Any(p => p.Id == session.Profile.Id)) return;
        var updated = _catalog.RecordConnected(session.Profile.Id, DateTimeOffset.UtcNow);
        try
        {
            _store.SaveCatalog(updated);
            _catalog = updated;
            RefreshConnections();
        }
        catch (Exception ex)
        {
            SetStatusText($"Connected, but last-connected history could not be saved: {ex.Message}");
        }
    }
    private void UpdateStatus()
    {
        SetStatusText(ActiveSession?.Status ?? "Ready");
        Title = ActiveSession is { } active ? $"{active.Profile.Name} — RemoteDock" : "RemoteDock";
        VmControlsButton.Visibility = ActiveSession?.Profile.Kind == ConnectionKind.HyperV ? Visibility.Visible : Visibility.Collapsed;
        ReconnectButton.IsEnabled = ActiveSession is not null;
        MultiMonitorButton.IsEnabled = !_focusMode && ActiveSession is { SupportsMultiMonitor: true };
        FocusMultiMonitorButton.IsEnabled = _multiMonitor;
    }

    private void SetStatusText(string status)
    {
        StatusText.Text = status.ReplaceLineEndings("\n").Split('\n', 2)[0].Trim();
        StatusText.ToolTip = status;
    }

    private void UpdateWelcome()
    {
        if (WelcomeAction is null) return;
        Welcome.Visibility = Tabs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var profile = SelectedEntry as ConnectionProfile ?? _catalog.OrderConnections(_catalog.Connections).FirstOrDefault();
        WelcomeAction.Content = profile is null ? "Add your first connection" : $"Connect to {profile.Name}";
        WelcomeDescription.Text = profile is null
            ? "Add a connection to a Windows desktop or a Hyper-V virtual machine."
            : "Your saved connections are ready. Choose one from the connections panel or open it below.";
    }

    private async void Welcome_Click(object sender, RoutedEventArgs e)
    {
        var profile = SelectedEntry as ConnectionProfile ?? _catalog.OrderConnections(_catalog.Connections).FirstOrDefault();
        if (profile is null) EditConnection(null); else await ConnectAsync(profile);
    }

    private void CloseSession(SessionView session)
    {
        var tab = Tabs.Items.Cast<ListBoxItem>().FirstOrDefault(t => ReferenceEquals(t.Tag, session));
        session.StatusChanged -= Session_StatusChanged;
        session.ConnectionEstablished -= Session_ConnectionEstablished;
        session.RemoteSessionEnded -= Session_RemoteSessionEnded;
        session.LeaveMultiMonitorRequested -= Session_LeaveMultiMonitorRequested;
        session.Dispose();
        SessionSurface.Children.Remove(session);
        var focusButton = FocusSessionButtons.Children.OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.Tag, tab));
        if (focusButton is not null) FocusSessionButtons.Children.Remove(focusButton);
        if (tab is not null) Tabs.Items.Remove(tab);
        if (Tabs.SelectedItem is null && Tabs.Items.Count > 0) Tabs.SelectedIndex = Tabs.Items.Count - 1;
        UpdateWelcome();
        UpdateStatus();
        SaveOpenSessions();
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSession is not { } session) return;
        ConnectionProfile? operationProfile = null;
        try
        {
            var profile = _catalog.Connections.FirstOrDefault(p => p.Id == session.Profile.Id) ?? session.Profile;
            var effective = HyperVHost.ForThisComputer(_catalog.Resolve(profile));
            var lockProfile = session.Profile.Kind == ConnectionKind.HyperV ? session.Profile : effective;
            if (!TryBeginVmOperation(lockProfile)) return;
            operationProfile = lockProfile;
            if (ActivateExistingSession(effective, session) is not null) return;
            if ((session.ConnectsToHost || session.IsAwaitingConnection) &&
                !await VmActions.PrepareConnectAsync(effective, ConfirmVmAction, () => _closeRequested, session.ReportOperation)) return;
            if (_closeRequested || !SessionSurface.Children.Contains(session)) return;
            session.Reconnect(effective, FindCredential(profile)?.Password);
            if (Tabs.Items.Cast<ListBoxItem>().FirstOrDefault(t => ReferenceEquals(t.Tag, session)) is { Content: StackPanel header } tab)
            {
                var label = (TextBlock)header.Children[0];
                label.Text = session.Profile.Name.ReplaceLineEndings(" ");
                tab.ToolTip = HyperVHost.Target(effective);
                label.ToolTip = effective.Kind == ConnectionKind.HyperV ? tab.ToolTip : effective.Name;
            }
        }
        catch (Exception ex) when (HyperVHost.ShouldOfferElevation(operationProfile ?? session.Profile, ex))
        {
            session.FinishOperation("Administrator access is needed for local Hyper-V management.");
            RequestElevation(operationProfile ?? session.Profile, ElevationAction.Connect);
        }
        catch (Exception ex) { session.FinishOperation($"Cannot reconnect: {ex.Message}"); }
        finally
        {
            if (operationProfile is not null) { session.FinishOperation(); EndVmOperation(operationProfile); }
        }
    }

    private void AutoHide_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveCatalog(_catalog with { AutoHideConnections = AutoHideBox.IsChecked == true }))
            AutoHideBox.IsChecked = _catalog.AutoHideConnections;
        UpdateSidebarLayout();
    }

    private void UpdateSidebarLayout()
    {
        _sidebarShowTimer.Stop();
        SidebarPopup.IsOpen = false;
        if (_catalog.AutoHideConnections)
        {
            SidebarDockHost.Content = null;
            SidebarPopup.Child = Sidebar;
            Sidebar.Width = 240;
        }
        else
        {
            SidebarPopup.Child = null;
            SidebarDockHost.Content = Sidebar;
            Sidebar.Width = Sidebar.Height = double.NaN;
        }
        bool hideNavigation = _focusMode || _fullScreen;
        Sidebar.Visibility = hideNavigation ? Visibility.Collapsed : Visibility.Visible;
        SidebarDockHost.Visibility = hideNavigation || _catalog.AutoHideConnections ? Visibility.Collapsed : Visibility.Visible;
        SidebarRail.Visibility = !hideNavigation && _catalog.AutoHideConnections ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = new GridLength(hideNavigation ? 0 : _catalog.AutoHideConnections ? 22 : 240);
    }

    private void RevealSidebar(object sender, RoutedEventArgs e)
    {
        _sidebarShowTimer.Stop();
        if (!_catalog.AutoHideConnections || _focusMode || _fullScreen) return;
        _sidebarHideTimer.Stop();
        Sidebar.Height = Math.Max(200, Workspace.ActualHeight);
        SidebarPopup.IsOpen = true;
    }

    private void SidebarRail_MouseEnter(object sender, MouseEventArgs e)
    {
        _sidebarHideTimer.Stop();
        if (SidebarPopup.IsOpen) return;
        _sidebarShowTimer.Stop();
        _sidebarShowTimer.Start();
    }
    private void ShowSidebarAfterDelay(object? sender, EventArgs e)
    {
        _sidebarShowTimer.Stop();
        if (!_closing && SidebarRail.IsMouseOver) RevealSidebar(SidebarRail, new RoutedEventArgs());
    }
    private void Sidebar_MouseEnter(object sender, MouseEventArgs e) => _sidebarHideTimer.Stop();
    private void Sidebar_MouseLeave(object sender, MouseEventArgs e)
    {
        _sidebarShowTimer.Stop();
        ScheduleSidebarHide();
    }
    private void Sidebar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => ScheduleSidebarHide();
    private void ConnectionsMenu_Closed(object sender, RoutedEventArgs e) => ScheduleSidebarHide();
    private void ScheduleSidebarHide() { if (SidebarPopup.IsOpen) { _sidebarHideTimer.Stop(); _sidebarHideTimer.Start(); } }
    private void HideSidebarAfterDelay(object? sender, EventArgs e)
    {
        _sidebarHideTimer.Stop();
        if (!Sidebar.IsMouseOver && !SidebarRail.IsMouseOver && !ConnectionsList.ContextMenu.IsOpen &&
            !(Sidebar.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox) && OwnedWindows.Count == 0)
            SidebarPopup.IsOpen = false;
    }
    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SidebarPopup.IsOpen && !Sidebar.IsMouseOver && !SidebarRail.IsMouseOver && !ConnectionsList.ContextMenu.IsOpen)
            SidebarPopup.IsOpen = false;
    }
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _sidebarShowTimer.Stop();
        SidebarPopup.IsOpen = false;
        _fullscreenReveal.Stop();
        FullscreenFocusPopup.IsOpen = false;
    }
    private void SidebarPopup_Closed(object? sender, EventArgs e) => _sidebarHideTimer.Stop();
    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) { if (SidebarPopup?.IsOpen == true) Sidebar.Height = Math.Max(200, Workspace.ActualHeight); }

    private void Focus_Click(object sender, RoutedEventArgs e) => ToggleFocus();
    private void ToggleFocus()
    {
        if (_fullScreen) return;
        ActiveSession?.BeginDisplayTransition();
        _focusMode = !_focusMode;
        Toolbar.Visibility = Tabs.Visibility = StatusBar.Visibility = _focusMode ? Visibility.Collapsed : Visibility.Visible;
        UpdateFocusChrome();
        UpdateSidebarLayout();
        RevealFocusSession();
        ActiveSession?.Activate();
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutDialog { Owner = this }.ShowDialog();

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void ToggleFullscreen()
    {
        if (_multiMonitor) { SetMultiMonitor(false); return; }
        if (!_fullScreen)
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            _preFullscreenPlacement = CaptureWindowPlacement();
            _previousState = WindowState;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _previousState;
        }
        _fullScreen = !_fullScreen;
        Toolbar.Visibility = Tabs.Visibility = StatusBar.Visibility = _focusMode || _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        UpdateFocusChrome();
        UpdateSidebarLayout();
        ActiveSession?.RefreshDisplay();
    }

    private void FocusSession_Click(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = ((Button)sender).Tag;
        ActiveSession?.Activate();
    }

    private void FocusSession_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Tabs.SelectedItem = ((Button)sender).Tag;
        e.Handled = true;
        Reconnect_Click(sender, e);
    }

    private void RevealFocusSession()
    {
        if (!_focusMode && !_fullScreen) return;
        Dispatcher.BeginInvoke(new Action(() => FocusSessionButtons.Children.OfType<Button>()
            .FirstOrDefault(b => ReferenceEquals(b.Tag, Tabs.SelectedItem))?.BringIntoView()), DispatcherPriority.Loaded);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { ToggleFocus(); e.Handled = true; }
    }

    private void ShowError(Exception ex, string title) => MessageDialog.ShowMessage(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        if (_closeRequested) { e.Cancel = true; return; }
        var sessions = SessionSurface.Children.OfType<SessionView>().ToArray();
        if (_vmOperation.CurrentCount == 0 || sessions.Any(s => s.ConnectsToHost && s.Profile.Kind == ConnectionKind.HyperV))
        {
            e.Cancel = true;
            _closeRequested = true;
            // Let the original Closing event finish before calling Close again.
            await Task.Yield();
            await _vmOperation.WaitAsync();
            try
            {
                foreach (var session in SessionSurface.Children.OfType<SessionView>().ToArray())
                    if (!await PrepareSessionDisconnectAsync(session)) { _closeRequested = false; return; }
                FinishClosing();
                Close();
            }
            finally { _vmOperation.Release(); }
            return;
        }
        FinishClosing();
    }

    private void FinishClosing()
    {
        SaveWindowPlacement();
        SaveOpenSessions();
        _closing = true;
        SidebarPopup.IsOpen = false;
        _sidebarHideTimer.Stop();
        foreach (var session in SessionSurface.Children.OfType<SessionView>().ToArray()) CloseSession(session);
        _sidebarShowTimer.Stop();
    }
}

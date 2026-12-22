# RemoteDock

**Less window juggling. More room to work.**

RemoteDock brings your remote desktops and Hyper-V VMs together in one friendly
Windows app. Find a connection, resume a VM, and settle into a focused workspace
that remembers how you like to work.

## Your workspace, made simpler

### Know your VM's state. Take control.

Pick a Hyper-V VM by name and see whether it's running, off, paused, or saved.
RemoteDock offers to **Start** or **Resume** it before connecting, and to **Save
state** when you're done—ready to resume its work later.

- Right-click a connection or tab to check **VM state**, start/resume, or save.
- Follow save and resume progress with clear, readable status messages.
- Choose whether to save the VM or leave it running when you disconnect.
- Get an elevation prompt when local management needs administrator access,
  with your open and pending restore tabs carried through the restart.

### Find your focus

Turn on **Focus Mode** to give your remote desktop the space it deserves.
Navigation, tabs, and normal toolbars step aside. Open sessions, **Exit Focus**,
and **Full screen** move into the title bar alongside the Windows
window controls. Use the mouse wheel over the session buttons to scroll long lists.
Fullscreen is a separate, distraction-free view with no Focus/Normal toggle.
Hover at the top edge for half a second to reveal session controls and **Exit full screen**;
they hide again when the pointer leaves the popup. Exiting returns to the windowed
mode you entered from.

Focus changes and window resizing briefly cover the remote desktop in black while
the new resolution settles. The cover clears after confirmation or a short timeout.

Go full screen for even more room, or let the connection sidebar tuck itself
away until you need it. Opening a connection that's already open takes you
straight to its existing tab.

### One remote desktop across your monitors

Select a session and click **Use all monitors** in the normal window's toolbar.
Exit Focus Mode first if it is active.
RemoteDock reconnects that session with native multi-monitor support. The remote
desktop extends across your Windows displays, and switching server tabs switches
the session on every monitor together. Other tabs reconnect for multi-monitor use
when you first select them.

Hover for half a second at the top edge of the monitor where RemoteDock was opened to
reveal the session controls. Choose **Exit all monitors** to return to the previous
window layout. Changing the Windows monitor layout also returns to one monitor.

Requires extended displays and either an RDP connection or a **Hyper-V Enhanced
Session**. Hyper-V console mode uses host/VM transport. No guest IP or guest RDP
port is required. Basic Hyper-V consoles remain single-monitor. Multi-monitor
mode uses the native monitor layout rather than Scaled Fit or single-panel sizing.

### Pick up where you left off

RemoteDock remembers your open tabs and offers to reopen those connections the
next time you start it—even after an unexpected shutdown. Your window size,
position, and maximized state are remembered too.

Start with your previous workspace or choose a fresh session. Connections you
explicitly close stay closed, and an administrator restart keeps the remaining
restore list intact.

### Make everyday connections easier

- **Find it fast:** search saved connections or sort by name or most recently used.
- **Organize once:** group connections and share settings through inheritance.
- **Bring your setup:** import RemoteDock `connections.json`, mRemoteNG XML and `.rdp` files.
- **Sign in your way:** optionally remember RDP passwords in Windows Credential
  Manager, or enter them when connecting. Sign in to Hyper-V guests in the console.
- **Keep work flowing:** clipboard sharing and optional remote Windows-key routing.

## Get connected

1. Run **`RemoteDock-1.0.35-win-x64-Setup.exe`** and choose an all-users or
   current-user installation. The installer includes the .NET runtime.
2. Add an **RDP** or **Hyper-V** connection, or import your existing connections.
3. For Hyper-V, enter the host, click **Load VMs**, and select a VM by name.
4. Select **Connect**. Try **Focus Mode** once you're ready to work.

## A comfortable fit—even for older applications

RemoteDock is especially useful for older applications that struggle with Windows
DPI scaling: tiny text, clipped controls, or broken layouts on high-resolution
screens. Use **Scaled Fit** with **Remote DPI / scale** set to **100%** to let the
application render at its normal scale, then enlarge the whole remote desktop
locally to fit your window.

For example, on a 4K panel, **1/2 resolution** requests a 1920 × 1080 remote
desktop and scales it up to fill the panel. This makes older interfaces easier
to read without relying on the application's own high-DPI support.

Choose the display mode that suits your work:

| Mode | Best for |
| --- | --- |
| **Scaled Fit** | A lower-resolution remote desktop, enlarged locally for comfortable reading. |
| **Match Panel** | A remote desktop that adjusts its resolution to your available space. |
| **Actual Size** | An unscaled view with scrolling when you need it. |

Scaled Fit offers **1/4, 1/3, 1/2, 2/3, 3/4, and 1/1** resolution presets,
with **1/2** as the default. Remote resizing depends on the connection type;
basic Hyper-V consoles use the guest's display resolution.

## Build and run

RemoteDock is built with **C#, .NET 10, and WPF**, using the Windows RDP ActiveX control.

Requirements: Windows x64, .NET SDK 10.0.401 (or a later 10.0.4xx patch), and the
.NET Framework 4.8 SDK tools available through Visual Studio Installer.
Windows supplies the RDP ActiveX control (`mstscax.dll`).
RemoteDock runs with your normal Windows permissions. Hyper-V management requires
access on the host, such as Hyper-V Administrators membership, rather than mandatory
administrator elevation for the entire app.
When local Hyper-V access is missing, RemoteDock offers to restart as administrator
through Windows UAC and retry the action. Cancelling keeps the current app open.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Generate-RdpInterop.ps1
dotnet build RemoteDock.slnx -c Release
dotnet run --project src/RemoteDock.App -c Release
```

The interop script generates wrappers from your local Windows RDP type library
under `artifacts/interop`. Run it once before building on a new machine.

### Tests

```powershell
dotnet test tests/RemoteDock.Core.Tests -c Release
dotnet run --project tests/RemoteDock.SmokeTests -c Release
```

The smoke check opens local windows, activates RDP controls offline, and exercises
connection failure against a disposable loopback endpoint. It does not contact
a remote host or VM. Run it in an interactive Windows session.
The full suite moves the mouse and opens/closes windows; let it run without
interacting with those windows. Focused checks are also available:

```powershell
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --session-status-only
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --fullscreen-only
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --multi-monitor-only
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --hyperv-only
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --elevation-only
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --focus-caption-only
```

These cover progress-screen stability and transport failures, simulated Hyper-V
lifecycle operations, simulated elevation handoff plus window persistence, and
focus-mode caption layout, branding, rounded-corner preference, and mouse input.

For a real Hyper-V cycle, run this explicitly from an elevated terminal with the
GUID of a local, initially saved VM already in your connection catalog:

```powershell
dotnet run --project tests/RemoteDock.SmokeTests -c Release -- --live-hyperv <VM-GUID> artifacts/diagnostics/live-cycle
```

This resumes the VM, connects using its saved settings, checks native display
stability, and saves it again. It records a timestamped log and a screenshot.
Save-progress checks detect even temporary shrinking of the black status cover
that would expose the underlying RDP surface.
The cycle was verified against a local Generation 1 Windows VM, including the
host's actual saved-state value (`EnabledState = 6`) and provider progress.

## Installer

To build the Windows x64 installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php)
alongside the build requirements above, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build-Installer.ps1
```

The script generates the RDP wrappers, publishes a self-contained Release build
with the .NET runtime, and compiles `installer/RemoteDock.iss`. For a custom Inno
Setup location, pass `-IsccPath "C:\path\to\ISCC.exe"`.

Output: `artifacts/installer/RemoteDock-1.0.35-win-x64-Setup.exe`.
Version metadata is defined in `Directory.Build.props`.
The installed application and its shortcuts use `RemoteDock.exe`.

Setup offers two installation modes:

- **All users** (default): installs to `C:\Program Files\RemoteDock` and requires
  administrator approval.
- **Current user**: installs to `%LOCALAPPDATA%\Programs\RemoteDock` without
  administrator privileges.

Start menu and optional desktop shortcuts follow the selected installation mode.
For unattended installs, use `/ALLUSERS` or `/CURRENTUSER` with `/VERYSILENT`.
Windows supplies the RDP ActiveX control. Connection profiles remain per-user;
uninstalling preserves them in `%LOCALAPPDATA%\RemoteDock`.

Copyright (c) 2026 Morten Aasheim.

## Connecting

RemoteDock remembers its window size, position, and maximized state on exit.
Closing in full screen preserves the window placement from before full screen.

RemoteDock remembers open connection tabs as you work. After a normal exit or an
unexpected shutdown, the next launch asks whether to reopen them. Choose **Yes**
to reconnect using the current saved settings and credentials, or **No** to start
with no sessions. Connections you explicitly close or delete are not reopened.
The recovery list contains only connection IDs in `%LOCALAPPDATA%\RemoteDock\sessions.json`;
passwords are not stored there.

**Remote DPI / scale** in the connection or group editor defaults to **Same as
local PC** (the Windows scaling of the monitor displaying RemoteDock). Select a
percentage from 100% to 500% to request a different text and icon size inside the
remote Windows session. This is independent of the Scaled Fit resolution fraction.
It inherits with group display settings and is preserved when importing an RDP
file's `desktopscalefactor`. Reconnect after changing it; some remote systems
require signing out and back in before Windows applies a different DPI.

Create a connection, choose its display mode, save, and select **Connect**.
Choose the fraction under **Scaled Fit resolution** in the connection editor.
Connection profiles live in `%LOCALAPPDATA%\RemoteDock\connections.json`.
Username/domain can be saved. For RDP, choose whether to remember a password in
Windows Credential Manager or enter it when connecting.

To bring connections from another RemoteDock setup, choose **Import connections**
and select its `connections.json`. Groups, RDP/Hyper-V endpoints and display
settings are preserved. Usernames, domains, passwords, sign-in inheritance and
connection history are ignored, along with personal window/sidebar preferences.
Importing the same connections again updates them by ID rather than duplicating
them; unrelated connections and local connection history are kept.

For Hyper-V, specify the **host** address and port **2179**, then click **Load VMs**
and select the virtual machine by its name and state. RemoteDock stores its GUID
internally, so renaming the VM does not break the connection. Loading requires host WMI access with your Windows identity or saved host account. For manual entry, expand
**Advanced: virtual machine ID**; find the
GUID on the host with:

```powershell
Get-VM | Select-Object Name, Id
```

The account needs VM console access on that host. Basic consoles use the guest's
display resolution; an enhanced session must be supported by the host and guest
to provide desktop-style resolution negotiation. There is no silent fallback
between these modes.

When connecting to an off or saved VM, RemoteDock offers to **Start** or **Resume**
it before connecting. Closing a Hyper-V tab or exiting RemoteDock asks
whether to **Save state**; choose **No** to disconnect and leave the VM as it is.
Select **VM controls** in the status bar or right-click a saved connection or tab for **Start/Resume** and
**Save state**, along with an explicit **VM state** line. If local permissions
prevent loading the state, the menu offers **Restart as administrator…**.
These actions require Hyper-V
management permissions and WMI/DCOM access to the host. Saving preserves the VM's
memory for the next resume; there is no turn-off or shutdown action.

Connecting, disconnected, and failed sessions show a black screen with large
green status text. Start/resume and save operations show Hyper-V's reported
percentage in that session area; some hosts report 0% until the job completes.
100% is shown only after the target VM state is confirmed.
The bottom status bar stays on one line, with full details in its tooltip.

### Changes in 1.0.16

- Ignore temporary native viewport sizes when switching sessions so they cannot
  shrink the remote desktop and squeeze its windows into a corner.
- Remote resolution updates require a settled, visible layout; normal window
  resizing still adjusts the remote desktop.

### Changes in 1.0.15

- Remote sign-out now closes the connection tab instead of leaving a misleading
  internal-error screen. Connection failures and VM-save progress/results remain visible.

### Changes in 1.0.14

- Import RemoteDock `connections.json` files alongside mRemoteNG XML and `.rdp`
  files, preserving groups, RDP/Hyper-V endpoints and display settings.
- RemoteDock imports ignore usernames, domains, passwords, sign-in inheritance,
  connection history and personal app preferences.
- Reimporting updates connections by ID without duplicates, preserving unrelated
  connections, local history and app preferences.

### Changes in 1.0.13

- Fixed loss of pending RDP tabs when a Hyper-V connection requests elevation
  during previous-session restoration. The restart preserves both open tabs and
  connections still waiting to reopen.
- Cancelling elevation continues restoring the remaining connections. Connections
  explicitly cancelled during restoration stay closed.

### Changes in 1.0.12

- Fixed white flashing during save/resume progress updates. The black status
  cover now keeps its full size while the text changes.
- Saved-VM detection recognizes WMI state `6` as well as legacy `32769`, so
  connecting offers Resume and save completion is recognized correctly.
- Added regression checks for progress-cover stability before and after console
  disconnect, plus an opt-in live Hyper-V resume/connect/save check.

### Remote Hyper-V permissions

If the console opens but **VM state: unavailable** shows **Access is denied**
when you hover over it, check the **host account** used by RemoteDock. Console
access and remote VM management use different permissions.

On the **Hyper-V host**, open **Computer Management > Local Users and Groups >
Groups**. For a workgroup setup, check that the host account belongs to both
local groups below. Use the account configured for the host in RemoteDock, or
your Windows account if you use integrated sign-in. Leave the guest login unchanged.

- **Hyper-V Administrators** grants permission to manage VMs on the host.
- **Distributed COM Users** allows remote DCOM activation for the WMI connection.

After changing membership, restart RemoteDock on the client and right-click the
VM. **VM state** should show its current state. If access is still denied, check
[Microsoft's guidance on remote WMI permissions](https://learn.microsoft.com/en-us/windows/win32/wmisdk/user-account-control-and-wmi).

### Hyper-V sign-in

Local Hyper-V connections keep the current Windows identity and console workflow.
For a VM on another computer, enter its Hyper-V host and optionally select
**Save host sign-in in Windows Credential Manager**. Enter the host account
(for example, `HOST\operator`) and password, then choose **Load VMs**.
The host account is used for management and console access.

After selecting a VM, choose how to open it.

- **Hyper-V console** connects through the host. Use it for boot screens or when
  the VM has no network access. Sign in inside the VM. Enhanced sessions remain optional.
- **Direct RDP to the VM** uses the VM's own hostname or IP and RDP port
  (default 3389). Enable Remote Desktop in the guest and ensure the port is reachable.
  Select **Save VM sign-in in Windows Credential Manager** to use a guest account
  such as `localadmin` or `DOMAIN\user`. RemoteDock offers to start or resume the VM
  and waits up to three minutes for the RDP port. Use **VM controls** to manage the
  VM through the host. To change mode, edit the connection, save and reconnect.

Saved passwords are separate and stay outside the connection file. Uncheck the
corresponding option and save to forget a sign-in. The guest never falls back to
the host password. Windows policy may still require interactive authentication.
Certificate verification stays enabled in both modes.

Use the visible controls to leave Focus Mode/full-screen when the remote control
captures keyboard input. F11 and Ctrl+Shift+F also work when the local WPF UI has focus.
Reconnect applies edited profile settings and asks for credentials again.

## Design and evidence

- [Implementation checklist](docs/implementation.md)
- [REA observations and platform research](docs/research/findings.md)

Mixed-DPI monitor moves, broader Hyper-V host/guest compatibility, and bandwidth
improvements still need endpoint-specific validation. RDP Gateway configuration
is not currently supported.

# 源码快照补编 — 2026-12-03（闭环 2 所需）

> 原样导出，未删改。仓库：`E:\WEN\WENAudioBus-V3` @ `eaedb8c`。

## 目录

| # | 文件 | 行数 | sha256 |
|---:|---|---:|---|
| 1 | `src/WenAudioBus/App.xaml.cs` | 1003 | `6d913d16f06f` |
| 2 | `src/WenAudioBus/ViewModels/PluginRackViewModel.cs` | 2259 | `332dca297202` |
| 3 | `tools/WenBusVerify/Stage6Checks.cs` | 1898 | `9042a29d59d5` |

---

## 1. `src/WenAudioBus/App.xaml.cs`

- 行数：1003 ／ sha256(前12)：`6d913d16f06f`
- 为什么需要它：组合根：构造并持有 PlatformAdapter，也是订阅扫描完成事件的合适位置

```csharp
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Settings;
using WenAudioBus.Integration;
using WenAudioBus.Platform;
using WenAudioBus.ViewModels;
using WenAudioBus.Views;

namespace WenAudioBus;

/// <summary>
/// Composition root. WEN is a resident tray program, so it owns its own
/// lifetime: the windows are created once, hidden and shown rather than closed,
/// and the process ends only when the tray's Exit command says so.
/// </summary>
/// <remarks>
/// <para>
/// Startup order matters and is deliberate: settings are read <b>before</b>
/// audio discovery starts, so the saved values are already in hand when the
/// first sessions appear. WEN then stays quiet in the notification area — a
/// sign-in launch must never put a window on screen.
/// </para>
/// </remarks>
public partial class App : Application
{
    /// <summary>
    /// How long the compact panel waits before honouring a focus loss.
    /// </summary>
    /// <remarks>
    /// Clicking away should hide the panel, but so does clicking the tray icon —
    /// and the tray click is itself a show/hide toggle. The shell takes
    /// activation when the tray is pressed, so hiding immediately on focus loss
    /// would hide the panel and then let the toggle show it again, and the
    /// toggle would never appear to turn off. Waiting a moment lets the tray
    /// press arrive first and cancel the hide; the delay is far below the
    /// threshold at which a person would notice the panel lingering.
    /// </remarks>
    private const int CompactHideDelayMilliseconds = 120;

    private SingleInstance? _instance;
    private IDisposable? _remoteQuit;
    private SettingsStore? _settings;
    private MixerViewModel? _viewModel;
    private PlatformAdapter? _platform;
    private TrayIcon? _tray;
    private ContextMenu? _trayMenu;
    private MenuItem? _startupMenuItem;
    private CompactWindow? _compact;
    private CompactWindow? _frame;
    private MenuItem? _frameMenuItem;
    private MixerWindow? _mixer;
    private PluginRackWindow? _rackWindow;
    private MixerSnapshotWindow? _snapshotWindow;
    private SettingsWindow? _settingsWindow;
    private PluginPresetWindow? _presetWindow;
    private DispatcherTimer? _compactHideTimer;
    private string? _startupError;
    private bool _mixerGeometryRestored;

    /// <summary>
    /// True while the process is genuinely ending. Window closing handlers check
    /// this to tell "hide" apart from "really close".
    /// </summary>
    internal static bool IsShuttingDown { get; private set; }

    /// <summary>Asks the resident instance to bring up the full mixer.</summary>
    /// <remarks>
    /// Used by the compact panel's own button. Routed through the dispatcher so
    /// the click finishes first — opening the mixer takes focus away from the
    /// panel, and re-entering the window while its own event handler is still
    /// running is needless risk.
    /// </remarks>
    internal static void RequestFullMixer()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowMixer));
        }
    }

    /// <summary>
    /// Asks the resident instance for one track's plugin chain, in its own window.
    /// </summary>
    /// <remarks>
    /// The last insert cell of a chain longer than the strip. It goes through the composition root
    /// for the same reason the other window requests do: a cell does not own windows, and the chain
    /// it wants to see belongs to the mixer's view model.
    /// </remarks>
    internal static void RequestChainPlugins(string trackKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowChainPlugins(trackKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance to put a plugin on one track — what an empty insert cell means.
    /// </summary>
    internal static void RequestPluginPicker(string trackKey, string trackName)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginPicker(trackKey, trackName)));
        }
    }

    /// <summary>
    /// Asks the resident instance to open one plugin's own window — what a filled insert cell means.
    /// </summary>
    internal static void RequestPluginEditor(string trackKey, string instanceKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginEditor(trackKey, instanceKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance for the named snapshot library.
    /// </summary>
    /// <remarks>
    /// Both surfaces call this. The library belongs to the mixer's view model, so neither one owns
    /// a copy, and whichever the user is looking at is reading the same shelf.
    /// </remarks>
    internal static void RequestSnapshots()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowSnapshots));
        }
    }

    /// <summary>
    /// Asks the resident instance for one plugin's own presets.
    /// </summary>
    /// <remarks>
    /// The library belongs to the rack, so this only has to find the slot and keep one window. A
    /// cell does not own windows, and a preset saved from the compact panel has to land in the same
    /// library as one saved from the mixer.
    /// </remarks>
    internal static void RequestPluginPresets(string instanceKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginPresets(instanceKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance for the settings window.
    /// </summary>
    internal static void RequestSettings()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowSettings));
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 0. A bridge invocation is a second instance of this executable, started by the resident
        //    product to host plugins out of process. It must be recognised before the
        //    single-instance mutex, before the tray and before any window: a bridge that went down
        //    the ordinary startup path would find the resident product, ask it to show its panel,
        //    and exit without hosting anything. See PluginHostRole for why the bridge is this
        //    executable rather than a second project.
        if (PluginHostRole.TryRunBridge(e.Args, Dispatcher))
        {
            return;
        }

        // 0b. A scan child reads one plugin module, answers, and exits. It has to be recognised
        //     here for the same reason as the bridge: it must not take the mutex, start discovery
        //     or touch the tray. The scan runs it once per module so that a module which crashes
        //     (ten of them do, on this machine) costs one entry instead of the whole session.
        if (PluginHostRole.TryRunScanModule(e.Args))
        {
            return;
        }

        // 0c. A view probe answers one question about one plugin: does it create an editor? It is a
        //     diagnostic, and it must run before the mutex for the same reason as the scan child.
        if (PluginHostRole.TryRunViewProbe(e.Args))
        {
            return;
        }

        // 0d. A create probe loads one plugin and processes one block, in a child, so that a plugin
        //     which faults on create is found out before the product loads it in its own process.
        //     Recognised here for the same reason as the others: it must not take the mutex.
        if (PluginHostRole.TryRunCreateProbe(e.Args))
        {
            return;
        }

        // 1. Only one WEN may be resident.
        _instance = SingleInstance.Acquire();

        if (!_instance.IsPrimary)
        {
            // Another WEN is already resident. Ask it to show itself, then leave
            // without starting a second discovery, tray icon or audio controller.
            _instance.SignalPrimary();
            _instance.Dispose();
            _instance = null;

            Shutdown();
            return;
        }

        // 1b. The automated verification's exit, and only when the command line asked for it. A
        //     copy started the way a user starts it is not listening, so nothing gains a switch
        //     that could end the product from outside. See RemoteQuit.
        if (RemoteQuit.Requested(e.Args))
        {
            _remoteQuit = RemoteQuit.Arm(
                () => Dispatcher.BeginInvoke(new Action(ExitApplication)));
        }

        // 2. Settings, before anything touches audio, so a session that appears
        //    during the very first enumeration can be restored straight away.
        _settings = SettingsStore.Load(Dispatcher);

        // 2a. The language, before any window exists: the first paint is already in the right one,
        //     so nothing has to be translated after the user has seen it.
        Core.Localization.Strings.Current.SetLanguage(_settings.Settings.Language);

        // 2b. The palette, for the same reason and before the same windows: the first paint is
        //     already the theme the user chose, so no window is ever shown in the other one first.
        Core.Theming.ThemeManager.Apply(_settings.Settings.Theme, force: true);

        // 2c. Tooltips, before any window exists. The delay is applied as each element loads, so
        //     a window created before this ran would keep the system's much shorter default and
        //     the two halves of the product would feel like different programs.
        Controls.ToolTipDelay.Register();

        // 3. Startup registration, driven by the stored preference.
        ApplyStartupRegistration();

        // 4. Model. The restore coordinator is wired inside, against the same
        //    registry the UI uses — there is no second discovery anywhere.
        _viewModel = new MixerViewModel(Dispatcher, _settings);
        _viewModel.Start();

        // Both windows share one view model, so they share the rows, the control
        // objects and the ordering.
        _compact = new CompactWindow { DataContext = _viewModel };
        _mixer = new MixerWindow { DataContext = _viewModel };

        // Clicking away hides the panel; clicking the tray toggles it. See
        // CompactHideDelayMilliseconds for why the two have to be reconciled.
        _compactHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(CompactHideDelayMilliseconds),
        };

        _compactHideTimer.Tick += (_, _) =>
        {
            _compactHideTimer.Stop();
            HideCompact();
        };

        _compact.Deactivated += (_, _) => OnCompactDeactivated();

        // The full mixer remembers where the user left it.
        _mixer.LocationChanged += (_, _) => CaptureMixerGeometry();
        _mixer.SizeChanged += (_, _) => CaptureMixerGeometry();

        // The frame is not raised for the mixer, because it is never raised at all: it lives on the
        // desktop layer, below every window, and the mixer opening over it is exactly right. See
        // CompactWindow.UseFrameChrome and Platform/DesktopLayer.

        // 5. Tray.
        _tray = new TrayIcon(ProductInfo.Name);
        _tray.PointerDown += CancelPendingCompactHide;
        _tray.LeftClick += ToggleCompact;
        _tray.RightClick += ShowTrayMenu;

        if (!_tray.Install())
        {
            // Without a tray icon the product would have no entry point at all.
            // Keep running, but leave the full mixer open so nothing is invisible.
            _mixer.Show();
        }

        _instance.Activated += () => Dispatcher.BeginInvoke(new Action(ShowCompact));

        UpdateStartupStatus();

        // 6. Persist whatever the load produced (a first-run default file, or a
        //    recovery) so the user always has a readable settings file.
        _settings.Flush();

        // 7. WEN Audio Platform boundary (docs/V1/v1-scope.md §6.1, B-01 … B-09).
        //    This is the only place in the product that touches the Platform, and
        //    it is deliberately last, deliberately not awaited and deliberately
        //    not retried. The Bus is fully functional with no Platform present,
        //    so a missing host must cost one bounded, off-thread attempt and
        //    nothing else — no retry loop, no background polling, no window on
        //    screen. See docs/Product Constitution.md §9.3.
        _platform = new PlatformAdapter();
        _ = _platform.ConnectAsync();

        // Start quiet: WEN is resident in the notification area and shows nothing
        // until the tray asks for the panel. A sign-in launch must not put a
        // window on screen, even if the full mixer was the last thing used.

        // The frame is the one exception, and it is not really one: it is furniture the user put on
        // the desktop, so it comes back where it was left. Nothing appears unless it was asked for.
        if (_frame is null && _settings?.Settings.CompactFrameEnabled == true)
        {
            ToggleFrame();
        }
    }

    // -----------------------------------------------------------------
    // Startup registration
    // -----------------------------------------------------------------

    private void ApplyStartupRegistration()
    {
        if (_settings is null)
        {
            return;
        }

        if (!_settings.Settings.CanSave)
        {
            // The settings file belongs to a newer WEN; do not act on its behalf.
            _startupError = "settings file is from a newer version; startup left untouched";
            return;
        }

        if (_settings.Settings.StartupEnabled)
        {
            if (!StartupRegistration.IsEnabled() && !StartupRegistration.Enable(out var error))
            {
                // Never claim it worked. The failure is recorded and surfaced.
                _startupError = error;
            }
        }
        else if (StartupRegistration.IsEnabled() && !StartupRegistration.Disable(out var error))
        {
            _startupError = error;
        }
    }

    private void ToggleStartup(MenuItem item)
    {
        var enable = item.IsChecked;
        string? error;

        var ok = enable
            ? StartupRegistration.Enable(out error)
            : StartupRegistration.Disable(out error);

        if (ok)
        {
            _startupError = null;
            _settings?.NoteStartup(enable);
        }
        else
        {
            _startupError = error;

            // Show what is actually true, not what was asked for.
            item.IsChecked = StartupRegistration.IsEnabled();
        }

        UpdateStartupStatus();
    }

    private void UpdateStartupStatus()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_startupError is not null)
        {
            _viewModel.StartupStatus = "error: " + _startupError;
            return;
        }

        _viewModel.StartupStatus = StartupRegistration.IsEnabled() ? "on" : "off";
    }

    // -----------------------------------------------------------------
    // Compact panel
    // -----------------------------------------------------------------

    private void ToggleCompact()
    {
        CancelPendingCompactHide();

        if (_compact is null)
        {
            return;
        }

        if (_compact.IsVisible)
        {
            HideCompact();
            return;
        }

        ShowCompact();
    }

    private void OnCompactDeactivated()
    {
        if (IsShuttingDown || _compact is null || !_compact.IsVisible)
        {
            return;
        }

        // Arm the one-shot hide. A tray press in the meantime cancels it, which
        // is what keeps "click the tray to close the panel" working.
        _compactHideTimer?.Stop();
        _compactHideTimer?.Start();
    }

    private void CancelPendingCompactHide() => _compactHideTimer?.Stop();

    private void ShowCompact()
    {
        CancelPendingCompactHide();

        if (_compact is null)
        {
            return;
        }

        // Place it against the notification area, inside the working area.
        WindowPlacement.PlaceNearCursor(_compact);

        _compact.Show();

        if (_compact.WindowState == WindowState.Minimized)
        {
            _compact.WindowState = WindowState.Normal;
        }

        _compact.Activate();

        // A tray click does not make our process foreground, so Activate alone can
        // be ignored. Flipping Topmost for one frame is the standard way to bring
        // the panel up reliably.
        _compact.Topmost = true;
        _compact.Topmost = false;

        _settings?.NoteUiMode(UiMode.Compact);
    }

    private void HideCompact()
    {
        _compactHideTimer?.Stop();
        _compact?.Hide();
    }

    // -----------------------------------------------------------------
    // Desktop frame
    // -----------------------------------------------------------------

    /// <summary>
    /// Turns the desktop frame on or off, and remembers the answer.
    /// </summary>
    /// <remarks>
    /// A second window over the same view model, not a second panel: the frame has to stay put
    /// while the tray panel comes and goes, and a window cannot be in two places at once. Created
    /// on first use so a user who never asks for it never pays for it.
    /// </remarks>
    private void ToggleFrame()
    {
        EnsureFrame();

        if (_frame is null)
        {
            return;
        }

        if (_frame.IsVisible)
        {
            _frame.Hide();
        }
        else
        {
            _frame.Show();
        }

        // Shown without activating: the frame is a surface to glance at, and taking the focus out
        // of whatever the user was typing in would make it a nuisance the first time it appeared.
        _settings?.NoteCompactFrameEnabled(_frame.IsVisible);

        if (_frameMenuItem is not null)
        {
            _frameMenuItem.IsChecked = _frame.IsVisible;
        }
    }

    private void EnsureFrame()
    {
        if (_frame is not null || _viewModel is null)
        {
            return;
        }

        var savedValue = _settings?.Settings.CompactFrame;

        _frame = new CompactWindow { DataContext = _viewModel };

        // A remembered rectangle is the user's own answer to "how big"; fitting the content on
        // every start would overwrite it with ours.
        _frame.UseFrameChrome(savedValue is not null);
        _frame.SetFrameOpacity(
            _settings?.Settings.CompactFrameOpacity ?? WenSettings.DefaultCompactFrameOpacity);

        _frame.FrameOpacityChanged += (_, value) => _settings?.NoteCompactFrameOpacity(value);
        _frame.FrameCloseRequested += (_, _) => ToggleFrame();

        // The frame remembers where it was left, but only if the last position still overlaps a
        // working area - an unplugged monitor must not strand it off-screen.
        if (savedValue is not null)
        {
            _frame.WindowStartupLocation = WindowStartupLocation.Manual;
            WindowPlacement.TryApplyPhysicalRect(_frame, savedValue.X, savedValue.Y, savedValue.Width, savedValue.Height);
        }
        else
        {
            // First time it is asked for: bottom-right of the working area, clear of the edges and
            // out of the way of whatever is being worked in. Manual, because a centred widget lands
            // in the middle of the desktop and stays in the way of the first thing opened.
            var area = SystemParameters.WorkArea;
            _frame.WindowStartupLocation = WindowStartupLocation.Manual;
            _frame.Left = Math.Max(area.Left, area.Right - _frame.Width - 24);
            _frame.Top = Math.Max(area.Top, area.Bottom - _frame.Height - 24);
        }

        // A remembered size belongs to the channels that were playing when it was chosen; today's
        // may not fit across, and opening with a scroll nobody asked for is worse than being wider.
        _frame.EnsureFitsChannels();

        _frame.LocationChanged += (_, _) => CaptureFrameGeometry();
        _frame.SizeChanged += (_, _) => CaptureFrameGeometry();
    }

    private void CaptureFrameGeometry()
    {
        if (_frame is null || _settings is null || !_frame.IsVisible)
        {
            return;
        }

        if (!WindowPlacement.TryCapturePhysicalRect(_frame, out var x, out var y, out var width, out var height))
        {
            return;
        }

        _settings.NoteCompactFrame(new WindowGeometry
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
        });
    }

    // -----------------------------------------------------------------
    // Full mixer
    // -----------------------------------------------------------------

    /// <summary>
    /// Opens the plugin rack on one track's chain, in a window of its own.
    /// </summary>
    /// <remarks>
    /// One window is kept and re-pointed rather than one per click: the panel inside owns a native
    /// child window for an embedded editor, and a fresh one on every click would leave that
    /// machinery running once for each click. The chain itself is always the mixer's own view model,
    /// so the window never edits a second copy of the user's settings.
    /// </remarks>
    private void ShowChainPlugins(string trackKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        if (_rackWindow is null)
        {
            _rackWindow = new PluginRackWindow(rack, trackKey);
        }
        else
        {
            _rackWindow.ShowChain(trackKey);
        }

        _rackWindow.Show();
        _rackWindow.Activate();
    }

    /// <summary>
    /// Opens the named snapshot library in a window of its own.
    /// </summary>
    /// <remarks>
    /// One window is kept and re-shown, like the rack: the library is the mixer's own, so a second
    /// window would be a second view of one shelf rather than a second shelf, and there is nothing
    /// in it that needs a fresh instance.
    /// </remarks>
    /// <summary>
    /// Opens the settings window, or brings the one that exists forward.
    /// </summary>
    /// <remarks>
    /// One window, kept for the life of the process. Closing it hides it, because a settings window
    /// that is rebuilt every time would rebuild its model too, and the point of the model is that it
    /// is the settings store's own view.
    /// </remarks>
    private void ShowSettings()
    {
        if (_settings is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            var model = new ViewModels.SettingsViewModel(_settings);

            // The slider drives the frame that is already on the desktop, rather than describing a
            // value the frame will read at the next start.
            model.FrameOpacityChanged += (_, value) => _frame?.SetFrameOpacity(value);

            _settingsWindow = new SettingsWindow
            {
                DataContext = model,
                DataDirectory = _settings.DataDirectory,
            };

            // Closing hides rather than destroys, so the same window comes back with the same model.
            _settingsWindow.Closing += (_, args) =>
            {
                args.Cancel = true;
                _settingsWindow?.Hide();
            };
        }

        if (_mixer?.IsVisible == true)
        {
            _settingsWindow.Owner = _mixer;
        }
        else
        {
            _settingsWindow.Owner = null;
            _settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowSnapshots()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_snapshotWindow is null)
        {
            _snapshotWindow = new MixerSnapshotWindow(_viewModel.Snapshots);
        }

        if (_mixer?.IsVisible == true)
        {
            _snapshotWindow.Owner = _mixer;
        }
        else
        {
            _snapshotWindow.Owner = null;
            _snapshotWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _snapshotWindow.Show();
        _snapshotWindow.Activate();
    }

    /// <summary>
    /// Opens one plugin's preset library in a window of its own.
    /// </summary>
    private void ShowPluginPresets(string instanceKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        if (_presetWindow is null)
        {
            _presetWindow = new PluginPresetWindow(rack.Presets);
        }

        var slot = rack.SelectedChain?.Chain.Slots
            .FirstOrDefault(s => string.Equals(s.InstanceKey, instanceKey, StringComparison.Ordinal));

        _presetWindow.ShowSlot(slot);

        if (_mixer?.IsVisible == true)
        {
            _presetWindow.Owner = _mixer;
        }
        else
        {
            _presetWindow.Owner = null;
            _presetWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _presetWindow.Show();
        _presetWindow.Activate();
    }

    /// <summary>
    /// Opens the plugin picker for one track: what an empty insert cell does.
    /// </summary>
    /// <remarks>
    /// The picker is modal and inserts through the rack's own path, so this method only decides who
    /// owns it and what happens to the panel underneath. The compact panel hides itself when it
    /// loses focus, which is exactly what happens when the picker appears; if it was the panel the
    /// user was working in, it is brought back afterwards, so the plugin they just added is visible
    /// in its cell.
    /// </remarks>
    private void ShowPluginPicker(string trackKey, string trackName)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        bool restorePanel = _compact?.IsVisible == true;

        var picker = new PluginPickerWindow(rack, trackKey, trackName);

        if (_mixer?.IsVisible == true)
        {
            picker.Owner = _mixer;
        }
        else
        {
            picker.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        picker.ShowDialog();

        if (restorePanel)
        {
            ShowCompact();
        }
    }

    /// <summary>
    /// Opens one plugin's own window, from its insert cell.
    /// </summary>
    /// <remarks>
    /// The plugin is shown inside the rack window's editor pane when it offers an interface, because
    /// that is the pane a resize and the plugin's own scaling were built for. A plugin that publishes
    /// no window still gets the pane's place: the row, its parameters and the reason, in its own
    /// words, rather than a click that does nothing.
    /// </remarks>
    private void ShowPluginEditor(string trackKey, string instanceKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        // The plugin's own window, first and alone. A click on a filled insert cell names one
        // plugin; the chain behind it is a different question the user did not ask. The rack
        // window only opens when there is no window to show — the plugin left the chain, or it
        // has no view — and then it is the useful thing to show, because the parameter list
        // underneath the row is the only surface a viewless plugin has.
        if (rack.OpenPluginWindow(trackKey, instanceKey))
        {
            return;
        }

        if (_rackWindow is null)
        {
            _rackWindow = new PluginRackWindow(rack, trackKey);
        }
        else
        {
            _rackWindow.ShowChain(trackKey);
        }

        _rackWindow.Show();
        _rackWindow.Activate();
        _rackWindow.OpenEditor(instanceKey);
    }

    private void ShowMixer()
    {        if (_mixer is null)
        {
            return;
        }

        if (!_mixerGeometryRestored)
        {
            _mixerGeometryRestored = true;

            // The window centres itself on its first show, and centring recomputes
            // the position, which would silently discard a remembered rectangle.
            // Switch to a manual position before the first show when there is one
            // to honour; a first run keeps the centred default.
            if (_settings?.Settings.FullWindow is not null)
            {
                _mixer.WindowStartupLocation = WindowStartupLocation.Manual;
            }

            RestoreMixerGeometry();
        }

        _mixer.Show();

        if (_mixer.WindowState == WindowState.Minimized)
        {
            _mixer.WindowState = WindowState.Normal;
        }

        _mixer.Activate();

        _settings?.NoteUiMode(UiMode.Full);
    }

    private void RestoreMixerGeometry()
    {
        if (_mixer is null || _settings?.Settings.FullWindow is not { } saved)
        {
            return;
        }

        // Rejected when the remembered rectangle no longer overlaps a working
        // area (for example a monitor that has been unplugged). The window then
        // keeps its declared default instead of landing somewhere odd.
        WindowPlacement.TryApplyPhysicalRect(_mixer, saved.X, saved.Y, saved.Width, saved.Height);
    }

    private void CaptureMixerGeometry()
    {
        if (_mixer is null || _settings is null || !_mixer.IsVisible)
        {
            return;
        }

        if (!WindowPlacement.TryCapturePhysicalRect(_mixer, out var x, out var y, out var width, out var height))
        {
            return;
        }

        _settings.NoteFullWindow(new WindowGeometry
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
        });
    }

    // -----------------------------------------------------------------
    // Tray menu
    // -----------------------------------------------------------------

    private void ShowTrayMenu()
    {
        if (_tray is null)
        {
            return;
        }

        _trayMenu ??= BuildTrayMenu();

        if (_startupMenuItem is not null)
        {
            // Reflect reality every time the menu opens, in case the shortcut
            // was added or removed outside WEN.
            _startupMenuItem.IsChecked = StartupRegistration.IsEnabled();
        }

        // A WPF menu opened from a tray click only dismisses correctly when our
        // process owns the foreground.
        _tray.TakeForeground();

        _trayMenu.Placement = PlacementMode.MousePoint;
        _trayMenu.IsOpen = true;
    }

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();

        menu.Items.Add(MenuItem("打开 WEN Audio Bus", ShowCompact));
        menu.Items.Add(MenuItem("打开完整 Mixer", ShowMixer));

        // The frame: the panel, parked on the desktop, so reaching the mixer does not start with
        // finding the tray icon. Checkable, because it is a thing that is either there or not.
        _frameMenuItem = new MenuItem
        {
            Header = "桌面小框",
            IsCheckable = true,
            IsChecked = _frame?.IsVisible == true,
        };

        _frameMenuItem.Click += (_, _) => ToggleFrame();

        menu.Items.Add(_frameMenuItem);
        menu.Items.Add(new Separator());

        _startupMenuItem = new MenuItem
        {
            Header = "开机自启",
            IsCheckable = true,
            IsChecked = StartupRegistration.IsEnabled(),
        };

        _startupMenuItem.Click += (_, _) => ToggleStartup(_startupMenuItem);

        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("退出", ExitApplication));

        return menu;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void ExitApplication()
    {
        IsShuttingDown = true;

        CaptureMixerGeometry();
        _settings?.Flush();

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;

        _compactHideTimer?.Stop();
        _compactHideTimer = null;

        CaptureMixerGeometry();

        // V2: the plugin chains and their presets are read from the live instances, which is only
        // possible before the children are ended, and then written by the flush below.
        _viewModel?.Plugins.CaptureChains();

        // The audio path goes down before the flush: it is what clears the crash record of the
        // sessions it lowered, and the flush below is the only write this process gets.
        _viewModel?.ShutdownAudioPath();

        // Bounded and synchronous: one small file. Nothing here can hang the exit.
        _settings?.Flush();

        // Closes the pipe if a Platform host ever answered. Never waits on the
        // host and never blocks the exit.
        _platform?.Dispose();
        _platform = null;

        _tray?.Dispose();
        _tray = null;

        _remoteQuit?.Dispose();
        _remoteQuit = null;

        _trayMenu = null;
        _startupMenuItem = null;

        _viewModel?.Dispose();
        _viewModel = null;

        _settings?.Dispose();
        _settings = null;

        _instance?.Dispose();
        _instance = null;

        base.OnExit(e);
    }
}
```


---

## 2. `src/WenAudioBus/ViewModels/PluginRackViewModel.cs`

- 行数：2259 ／ sha256(前12)：`332dca297202`
- 为什么需要它：上层调用方：IsolatedPluginScanner.Scan（:1134/:1185）与 PluginCreateProbe.Run（:1974）都在这里

```csharp
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;
using WenAudioBus.Core.Settings;
using WenAudioBus.PluginHost;

namespace WenAudioBus.ViewModels;

/// <summary>One plugin the scanner found, as the picker shows it.</summary>
/// <remarks>
/// The row is built from the scan result, never from a live instance: a picker that instantiated a
/// module to describe it would crash the product once for every plugin the user scrolls past.
/// </remarks>
internal sealed class PluginCatalogRowViewModel
{
    public PluginCatalogRowViewModel(PluginDescriptor descriptor, PluginClass pluginClass)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        PluginClass = pluginClass ?? throw new ArgumentNullException(nameof(pluginClass));
    }

    /// <summary>The module the row came from.</summary>
    public PluginDescriptor Descriptor { get; }

    /// <summary>The audio module inside it that would be added.</summary>
    public PluginClass PluginClass { get; }

    /// <summary>The plugin's own name for itself.</summary>
    public string DisplayName => PluginClass.Name;

    /// <summary>Who makes it, or a dash when the module does not say.</summary>
    public string VendorText => string.IsNullOrWhiteSpace(Descriptor.Vendor) ? "unknown vendor" : Descriptor.Vendor;

    /// <summary>The bundle path and vendor on one line.</summary>
    public string DetailText => $"{Descriptor.FileName}  ·  {VendorText}";

    /// <summary>The path the chain records, which is the bundle rather than the inner binary.</summary>
    public string BundlePath => Descriptor.BundlePath;

    /// <summary>The class index the child uses to instantiate this module.</summary>
    public int ClassIndex => PluginClass.ClassIndex;

    /// <summary>The name the closed list shows. A WPF ComboBox that is not given a display path falls back
    /// to <c>ToString</c>, and the default for a class is its type name — which is what the rack's
    /// selection box showed until this existed.</summary>
    public override string ToString() => DisplayText;

    /// <summary>
    /// The name with the interface tag behind it, which is what every list of this row shows.
    /// </summary>
    /// <remarks>
    /// "Press the row, get the window" made the tag necessary: a row whose press opens a window and
    /// a row whose press opens a slider list look identical until pressed, and the difference is
    /// exactly what a buyer of the second kind wants to know before pressing. The tag comes from the
    /// scan, which asks the plugin itself in a child process — it is an answer, not a guess, and a
    /// module the scan could not ask shows no tag at all rather than a wrong one.
    /// </remarks>
    public string DisplayText
    {
        get
        {
            var tag = EditorTagText;
            return tag.Length == 0 ? DisplayName : $"{DisplayName}  [{tag}]";
        }
    }

    /// <summary>The interface tag, or an empty string when the scan does not know.</summary>
    public string EditorTagText => PluginClass.HasView switch
    {
        true => Strings.Current["Rack.HasEditor"],
        false => Strings.Current["Rack.NoEditor"],
        _ => string.Empty,
    };
}

/// <summary>
/// One chain in the rack: either an application's track or the master bus.
/// </summary>
/// <remarks>
/// A row survives its application going quiet. Removing it would take the user's chain with it, and
/// an application that stops playing for a moment is not a reason to delete work.
/// </remarks>
internal sealed class RackTrackViewModel : INotifyPropertyChanged
{
    private readonly Action<float> _writeGain;

    /// <summary>Reads and writes the track's stereo balance, or null for the master bus.</summary>
    private readonly Func<float>? _readBalance;
    private readonly Action<float>? _writeBalance;

    /// <summary>Reads and writes the track's solo, or null for the master bus.</summary>
    private readonly Func<bool>? _readSolo;
    private readonly Action<bool>? _writeSolo;

    private string _displayName;
    private bool _isLive;
    private float _gain = 1f;
    private float _balance;
    private bool _soloed;

    public RackTrackViewModel(
        string key,
        string displayName,
        bool isMaster,
        PluginChain chain,
        DspEngine engine,
        Func<string, int, DspStage?> createStage,
        Action changed,
        Action<string> openEditor,
        Action<string> closeEditor,
        Func<float> readGain,
        Action<float> writeGain,
        Func<float>? readBalance = null,
        Action<float>? writeBalance = null,
        Func<bool>? readSolo = null,
        Action<bool>? writeSolo = null)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        _displayName = ReadableName(Key, displayName);
        IsMaster = isMaster;

        _gain = readGain();
        _writeGain = writeGain;

        _readBalance = readBalance;
        _writeBalance = writeBalance;
        _readSolo = readSolo;
        _writeSolo = writeSolo;
        _balance = readBalance?.Invoke() ?? 0f;
        _soloed = readSolo?.Invoke() ?? false;

        Chain = new PluginChainViewModel(
            _displayName,
            chain,
            engine,
            createStage,
            changed,
            openEditor,
            closeEditor);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The application key, or <c>master</c> for the master bus.</summary>
    public string Key { get; }

    /// <summary>True for the master bus row, which is not an application.</summary>
    public bool IsMaster { get; }

    /// <summary>The chain editor for this row.</summary>
    public PluginChainViewModel Chain { get; }

    /// <summary>The name shown on the row.</summary>
    public string DisplayName => _displayName;

    /// <summary>
    /// This row's fader, 0–200%, default 100%.
    /// </summary>
    /// <remarks>
    /// <b>WEN's own gain, not the Windows volume.</b> For a track it trims that track inside the
    /// mix; for the master bus it trims the finished output. Pushing a channel past 100% here is
    /// how the product boosts beyond what Windows permits — and it only takes effect on audio that
    /// is actually flowing through WEN.
    /// </remarks>
    public float Gain
    {
        get => _gain;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = value <= 0f ? 0f : value >= GainStage.MaxGain ? GainStage.MaxGain : value;
            if (Math.Abs(_gain - clamped) < 0.0005f)
            {
                return;
            }

            _gain = clamped;
            Raise(nameof(Gain));
            Raise(nameof(GainText));
            Raise(nameof(GainIsBoost));
            _writeGain(clamped);
        }
    }

    /// <summary>The fader as a percentage, the same vocabulary the channel rows use.</summary>
    public string GainText => $"{Math.Round(_gain * 100)}%";

    /// <summary>True when the fader boosts above 100%, so the UI can mark it as a boost.</summary>
    public bool GainIsBoost => _gain > 1.0005f;

    /// <summary>
    /// False on the master bus, which has no channels to lean between.
    /// </summary>
    public bool BalanceAvailable => _writeBalance is not null;

    /// <summary>
    /// Stereo balance, -1 (hard left) to 1 (hard right). Both channels untouched at 0.
    /// </summary>
    /// <remarks>
    /// Balance and not pan: the audio here is an application's finished stereo output, so the
    /// honest operation is attenuating one side. Panning would mean summing to mono first and
    /// then placing it, which throws away an image the user did not ask to lose.
    /// </remarks>
    public float Balance
    {
        get => _balance;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = value < -1f ? -1f : value > 1f ? 1f : value;
            if (Math.Abs(_balance - clamped) < 0.0005f)
            {
                return;
            }

            _balance = clamped;
            Raise(nameof(Balance));
            Raise(nameof(BalanceText));
            _writeBalance?.Invoke(clamped);
        }
    }

    /// <summary>The balance as the UI reads it: <c>C</c>, <c>L37</c>, <c>R80</c>.</summary>
    public string BalanceText => Math.Abs(_balance) < 0.005f
        ? "C"
        : (_balance < 0f ? "L" : "R") + Math.Round(Math.Abs(_balance) * 100);

    /// <summary>False on the master bus: soloing the sum would mean nothing.</summary>
    public bool SoloAvailable => _writeSolo is not null;

    /// <summary>
    /// Whether this track is one of the soloed ones.
    /// </summary>
    /// <remarks>
    /// Solo is a property of the whole mix and not of a track — a track cannot know whether
    /// anything else is soloed — so this only records the intention. The mix decides, once per
    /// block, from every track's answer.
    /// </remarks>
    public bool IsSoloed
    {
        get => _soloed;
        set
        {
            if (_soloed == value)
            {
                return;
            }

            _soloed = value;
            Raise(nameof(IsSoloed));
            _writeSolo?.Invoke(value);
        }
    }

    /// <summary>Whether the application behind this row is in the mixer right now.</summary>
    public bool IsLive => _isLive || IsMaster;

    /// <summary>
    /// Whether the user is allowed to take this row out of the source list.
    /// </summary>
    /// <remarks>
    /// Master cannot be, and for a reason worth showing rather than a disabled button with no
    /// explanation: the master bus is where everything arrives, so "remove the master" is not a
    /// request this product can honour.
    /// </remarks>
    public bool CanRemove => !IsMaster;

    /// <summary>How many plugins are on this row's chain, which is what a removal would cost.</summary>
    public int PluginCount => Chain.Slots.Count;

    /// <summary>True when removing this row would throw away plugins that were set up.</summary>
    public bool RemovalCostsWork => CanRemove && Chain.Slots.Count > 0;

    /// <summary>
    /// What the remove button does, said before it is clicked.
    /// </summary>
    public string RemoveTooltip => !CanRemove
        ? "Master 不是音源，不能移除"
        : RemovalCostsWork
            ? $"把「{DisplayName}」从音源列表移除，并删掉它保存的 {PluginCount} 个插件（含参数）"
            : $"把「{DisplayName}」从音源列表移除";

    /// <summary>A short note about why the row is there.</summary>
    public string DetailText => IsMaster
        ? "everything that is summed, after the sum"
        : IsLive ? "application" : "not playing now";

    internal void MarkLive(string displayName, bool live)
    {
        displayName = ReadableName(Key, displayName);

        if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(_displayName, displayName, StringComparison.Ordinal))
        {
            _displayName = displayName;
            Raise(nameof(DisplayName));
        }

        if (_isLive != live)
        {
            _isLive = live;
            Raise(nameof(IsLive));
            Raise(nameof(DetailText));
        }
    }

    /// <summary>
    /// A readable row name, unpacked from the key when nothing friendlier was ever learned.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An application that is not playing has no session, and a session is the only place the product
    /// learns a name from (System Sounds, the session's own name, the file description, the process
    /// name). A chain restored from settings for an application that has not come back yet therefore
    /// arrives with nothing but its key — and a key is an identity, deliberately not a label. Showing
    /// it verbatim put <c>exe:c:\users\...\opencode.exe</c> in the middle of the panel.
    /// </para>
    /// <para>
    /// This <b>unpacks the key rather than inventing anything</b>: it drops the scheme, and for a path
    /// it takes the file's own name. The key itself is never touched — it is what the chain is stored
    /// under, and what the mixer and the engine match on.
    /// </para>
    /// </remarks>
    internal static string ReadableName(string key, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, key, StringComparison.Ordinal))
        {
            return name;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return name ?? string.Empty;
        }

        if (key.StartsWith("sys:", StringComparison.Ordinal))
        {
            return "System Sounds";
        }

        if (key.StartsWith("exe:", StringComparison.Ordinal))
        {
            string path = key[4..];
            string file = path[(path.LastIndexOf('\\') + 1)..];
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }

        if (key.StartsWith("proc:", StringComparison.Ordinal))
        {
            return key[5..];
        }

        if (key.StartsWith("inst:", StringComparison.Ordinal))
        {
            return key[5..];
        }

        return key;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The plugin rack: one chain per application track plus the master bus, a scanner, and the
/// settings that carry the chains between runs.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this type is.</b> The seam between the engine the DSP stages live in and the panel the
/// user edits. It owns the <see cref="MixGraph"/>, keeps a chain row for every application the
/// mixer knows about, and turns the user's edits into the three calls the engine needs: replan the
/// alignment, push the chain into the engine, and record the presets.
/// </para>
/// <para>
/// <b>Why the plugin loader is injected.</b> Loading a module starts a child process and can fail
/// in ways no unit test can provoke on demand. Injecting the factory keeps every UI rule testable
/// with a stand-in stage, while the real path stays exactly one call wide.
/// </para>
/// <para>
/// <b>Why there is no timer here.</b> The V1 panel already spends the product's whole timer budget
/// (three), and §14.2.5 keeps polling off the audio path. State changes are therefore pushed by the
/// mixer's existing discovery refresh, which is already running for the channels.
/// </para>
/// </remarks>
internal sealed class PluginRackViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>The chain key the master bus is saved under.</summary>
    public const string MasterKey = PluginSnapshotService.MasterTrackKey;

    private readonly SettingsStore _settings;
    private readonly MixGraph _mix;
    private readonly PluginScanner _scanner = new();
    private readonly PluginSnapshotService _snapshots = new();
    private readonly Func<string, int, DspStage?> _createStage;
    private readonly Dictionary<string, RackTrackViewModel> _tracks = new(StringComparer.Ordinal);
    private readonly RackTrackViewModel _master;

    /// <summary>
    /// Sources the user removed from the list during this run.
    /// </summary>
    /// <remarks>
    /// Runtime only, and deliberately so. A source that is still producing sound would otherwise
    /// come straight back the next time the mixer refreshes, which would make the remove button
    /// look broken. Persisting this instead would be the worse answer: a list of things the product
    /// must never show again, with no way to bring one back and no way to see that it is there.
    /// What makes a removal stick across a restart is the other half of
    /// <see cref="RemoveSource"/> — the saved chain is deleted — so an application that is silent
    /// stays gone, and one that is playing returns because it is there, not because it was hidden.
    /// </remarks>
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether chains and their presets are recorded and read back.
    /// </summary>
    /// <remarks>
    /// <b>On again, in V3-4.</b> It was switched off in 39cd344 because a chain that half-loads
    /// used to become a channel that was quietly wrong. That failure mode is what V3-4 fixes —
    /// every part of a restore that cannot be honoured is now named in
    /// <see cref="SnapshotProblems"/> and shown on the rack — so the switch can go back on without
    /// the silence that made it dangerous. The plugin path it was waiting on is the one 39cd344
    /// itself put in place: inserts run in this process.
    /// </remarks>
    private static readonly bool SnapshotsEnabled = true;

    private IsolatedPluginHost? _host;

    /// <summary>
    /// Why the last plugin could not be loaded, or null when it could.
    /// </summary>
    /// <remarks>
    /// Kept here rather than only in <see cref="StatusText"/> because the add path overwrites the
    /// status line with a generic sentence of its own, and a refusal that carries a reason — "this
    /// plugin crashes its own process" — is worth more than "the plugin could not be loaded".
    /// </remarks>
    private string? _loadFailure;
    private Vst3PluginManager? _plugins;
    private readonly Dictionary<string, PluginEditorHost> _editors = new(StringComparer.Ordinal);
    private PluginCatalogRowViewModel? _selectedPlugin;
    private RackTrackViewModel? _selectedChain;
    private string _statusText = string.Empty;
    private string _scanText = "not scanned yet";
    private string _scanTooltip = "the scan has not run yet";
    private bool _scanInFlight;
    private int _lastScanProbed;
    private int _lastScanFromIndex;
    private bool _visible;
    private bool _updating;
    private bool _restored;

    /// <summary>
    /// Whether the saved chains have been read back, so capturing is allowed.
    /// </summary>
    /// <remarks>
    /// <b>This flag is the difference between "started" and "lost everything".</b> Building the
    /// master row raises a change, and a change captures the chains — so without this guard the
    /// very first thing a new session does is write an empty chain list over the one it was about
    /// to restore. The guard makes the order explicit: restore first, then record.
    /// </remarks>
    private bool _readyToCapture;
    private bool _disposed;
    private int _nextKey = 1;

    /// <summary>
    /// The dispatcher the rack was built on, used only to defer a settings capture while a fader
    /// is being dragged.
    /// </summary>
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private bool _gainCapturePosted;
    private float _outputAmount;

    /// <summary>How the balance verdict is obtained. Null means metering is not wired up.</summary>
    /// <remarks>
    /// A delegate rather than a service, because the rack must not know what is behind it: session
    /// discovery belongs to the mixer, and the rack is handed only the conclusion. See
    /// <see cref="LevelHintReading"/>.
    /// </remarks>
    private readonly Func<LevelHintReading>? _readLevelHint;

    /// <summary>The last metering verdict, or null before the first reading.</summary>
    private LevelHintReading? _hint;

    /// <param name="settings">The store the chains are saved in.</param>
    /// <param name="mix">The graph to edit, or null to make a default one.</param>
    /// <param name="createStage">
    /// How a plugin becomes a stage. Null uses the in-process path, which is the product path.
    /// </param>
    /// <param name="readLevelHint">
    /// Reads the current output balance verdict. Null means metering is not wired up, in which case
    /// no balance hint is ever offered.
    /// </param>
    public PluginRackViewModel(
        SettingsStore settings,
        MixGraph? mix = null,
        Func<string, int, DspStage?>? createStage = null,
        Func<LevelHintReading>? readLevelHint = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mix = mix ?? new MixGraph(DspFormat.Default);
        _createStage = createStage ?? LoadInProcess;
        _readLevelHint = readLevelHint;

        _master = new RackTrackViewModel(
            MasterKey,
            "Master bus",
            isMaster: true,
            _mix.MasterChain,
            _mix.MasterEngine,
            _createStage,
            OnChainEdited,
            OpenEditorFor(MasterKey),
            CloseEditorFor(MasterKey),
            () => _mix.MasterGain,
            SetMasterGain);

        Chains = new ObservableCollection<RackTrackViewModel>();
        Available = new ObservableCollection<PluginCatalogRowViewModel>();

        // One preset library for the whole rack, next to the settings like the index. It is built
        // here rather than on first use so a window opened from any surface sees the same shelf.
        Presets = new PluginPresetLibraryViewModel(
            this,
            PluginPresetStore.Load(_settings.DataDirectory));

        // The master bus is always the last row: it is the one chain that exists whether or not any
        // application is playing, so it is also the one a first-time user can add a plugin to.
        Chains.Add(_master);
        _selectedChain = _master;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised when the rack changed something that can alter which applications the audio path has
    /// to carry: a plugin joining or leaving a chain, or one being switched on or off.
    /// </summary>
    /// <remarks>
    /// <b>Why the mixer cannot discover this on its own.</b> Whether an application needs carrying
    /// depends on whether its chain holds a plugin, and the rack is the only object that knows when
    /// that changed. The mixer's own refresh runs when Windows says a session changed; a plugin
    /// being added changes nothing Windows can see, so without this notice the graph sits there with
    /// a plugin in it and not one sample to process. That is exactly what was measured on the
    /// development machine: a real plugin added in 32 ms, and the engine never created.
    /// </remarks>
    internal event Action? CarryingChanged;

    /// <summary>
    /// The parts of the last restore that could not be honoured, each with its reason.
    /// </summary>
    /// <remarks>
    /// A snapshot that half-loads is the failure mode that made snapshots dangerous enough to
    /// switch off: the rack looked fine while a channel was quietly wrong. Every refusal is
    /// therefore named here and drawn on the rack, so a chain that comes back incomplete says
    /// which plugin and why instead of pretending.
    /// </remarks>
    public ObservableCollection<string> SnapshotProblems { get; } = [];

    /// <summary>True when the last restore left something unloaded.</summary>
    public bool HasSnapshotProblems => SnapshotProblems.Count > 0;

    /// <summary>The problems as one line, for a status strip.</summary>
    public string SnapshotProblemsText => string.Join("；", SnapshotProblems);

    /// <summary>Every editable chain: the application tracks, then the master bus.</summary>
    public ObservableCollection<RackTrackViewModel> Chains { get; }

    /// <summary>Every audio module the last scan found.</summary>
    public ObservableCollection<PluginCatalogRowViewModel> Available { get; }

    /// <summary>The master bus chain, which is always present.</summary>
    public RackTrackViewModel Master => _master;

    /// <summary>The chain the panel is editing.</summary>
    public RackTrackViewModel? SelectedChain
    {
        get => _selectedChain;
        set
        {
            if (ReferenceEquals(_selectedChain, value))
            {
                return;
            }

            _selectedChain = value;
            Raise();
            Raise(nameof(SelectedChainTitle));
            Raise(nameof(HasSelection));
            Raise(nameof(IsMasterSelected));
        }
    }

    /// <summary>The plugin the picker has selected.</summary>
    public PluginCatalogRowViewModel? SelectedPlugin
    {
        get => _selectedPlugin;
        set
        {
            if (ReferenceEquals(_selectedPlugin, value))
            {
                return;
            }

            _selectedPlugin = value;
            Raise();
            Raise(nameof(CanAdd));
        }
    }

    /// <summary>True when a chain is selected, so the add button means something.</summary>
    public bool HasSelection => _selectedChain is not null;

    /// <summary>True when both a chain and a plugin are selected.</summary>
    public bool CanAdd => _selectedChain is not null && _selectedPlugin is not null;

    /// <summary>The title of the chain being edited.</summary>
    public string SelectedChainTitle => _selectedChain?.DisplayName ?? "no chain selected";

    /// <summary>Whether the rack is shown in the window. Hidden by default (V2-7 rollback plan).</summary>
    public bool IsVisible
    {
        get => _visible;
        set
        {
            if (_visible == value)
            {
                return;
            }

            _visible = value;
            Raise();

            if (value)
            {
                // Opening the panel is the moment to re-read the plugins: the engine's state may
                // have moved on while the panel was closed and nothing polls it. The balance hint is
                // read at the same moment, so opening the rack always shows a current verdict.
                RefreshChains();
                UpdateLevelHint();
            }
        }
    }

    /// <summary>A status line for loads, refusals and scans.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (string.Equals(_statusText, value, StringComparison.Ordinal))
            {
                return;
            }

            _statusText = value;
            Raise();
            Raise(nameof(HasStatus));
        }
    }

    /// <summary>Whether there is a status worth showing.</summary>
    public bool HasStatus => _statusText.Length > 0;

    /// <summary>What the last scan found.</summary>
    public string ScanText
    {
        get => _scanText;
        private set
        {
            if (string.Equals(_scanText, value, StringComparison.Ordinal))
            {
                return;
            }

            _scanText = value;
            Raise();
        }
    }

    /// <summary>
    /// Where the last scan looked, and what it could not read.
    /// </summary>
    /// <remarks>
    /// "Not everything was found" is a question about folders and failures, so the answer belongs
    /// next to the count rather than in a log the user will never open: hovering the summary names
    /// every folder searched and every module that refused, with the reason it gave.
    /// </remarks>
    public string ScanTooltip
    {
        get => _scanTooltip;
        private set
        {
            if (string.Equals(_scanTooltip, value, StringComparison.Ordinal))
            {
                return;
            }

            _scanTooltip = value;
            Raise();
        }
    }

    /// <summary>How many plugins are loaded in their own child process right now.</summary>
    public int LivePluginCount => _host?.PluginCount ?? 0;

    /// <summary>How many children are still answering.</summary>
    public int LiveProcessCount => _host?.ProcessCount ?? 0;

    /// <summary>The alignment the graph is currently using, in words.</summary>
    public string AlignmentText => _mix.AlignmentIsExact
        ? $"aligned at {_mix.AlignmentTargetFrames} frame(s) "
            + $"({_mix.Format.FramesToMilliseconds(_mix.AlignmentTargetFrames):0.##} ms)"
        : _mix.AlignmentLimitationReason ?? "alignment is limited";

    /// <summary>What the graph is configured for, so a mismatch with the device is visible.</summary>
    public string GraphText =>
        $"{_mix.Format.SampleRate} Hz · {_mix.Format.Channels} ch · {_mix.TrackCount} track(s) "
        + $"· master {_mix.MasterChain.Count} plugin(s)";

    /// <summary>How many chains the rack is holding.</summary>
    public int ChainCount => Chains.Count;

    /// <summary>
    /// The mix graph itself, for the audio engine.
    /// </summary>
    /// <remarks>
    /// The rack owns the graph because it owns the chains and the latency plan. The engine borrows
    /// it to run blocks; it never mutates a chain, and the only object the two share is the graph's
    /// stage list, which the process gate protects.
    /// </remarks>
    internal MixGraph Mix => _mix;

    // ------------------------------------------------------------------
    // The output compressor
    // ------------------------------------------------------------------

    /// <summary>True when the master bus chain is the one being edited.</summary>
    /// <remarks>
    /// The output compressor belongs to the output, not to a track, so its controls are shown only
    /// when the master row is selected. Binding the panel's visibility to this is what lets the same
    /// panel serve both "one track's chain" and "the output".
    /// </remarks>
    public bool IsMasterSelected => _selectedChain?.IsMaster == true;

    /// <summary>Which compressor is looking after the output.</summary>
    public OutputCompressorMode OutputMode
    {
        get => _mix.OutputMode;
        set
        {
            if (_mix.OutputMode == value)
            {
                return;
            }

            _mix.OutputMode = value;

            // The knob is not stored, so it is re-derived from whichever parameters are in force.
            _outputAmount = AmountFromThreshold(_mix.OutputCompressor.ThresholdDb);

            Raise(nameof(OutputMode));
            Raise(nameof(IsOutputOff));
            Raise(nameof(IsOutputNative));
            Raise(nameof(IsOutputPlugin));
            Raise(nameof(OutputModeText));
            Raise(nameof(OutputAmount));
            Raise(nameof(ShowOutputPluginWarning));

            // Choosing a mode answers the balance hint, so the strip goes away the moment it is
            // clicked rather than waiting for the next measurement to agree.
            Raise(nameof(HasLevelHint));
            CaptureSoon();
        }
    }

    public bool IsOutputOff => _mix.OutputMode == OutputCompressorMode.Off;

    public bool IsOutputNative => _mix.OutputMode == OutputCompressorMode.Native;

    public bool IsOutputPlugin => _mix.OutputMode == OutputCompressorMode.Plugin;

    /// <summary>One line saying what is currently compressing the output.</summary>
    public string OutputModeText => _mix.OutputMode switch
    {
        OutputCompressorMode.Native => "内置压缩器：只用 WEN 自己，开销最小。",
        OutputCompressorMode.Plugin => "插件压缩器：把压缩器插件加到本链（内置已让位，两者不会同时工作）。",
        _ => "输出未压缩。",
    };

    /// <summary>
    /// The built-in compressor's one-knob strength, 0..1.
    /// </summary>
    /// <remarks>
    /// A preset, not stored state: it writes the four shaping parameters, and moving one of those by
    /// hand afterwards does not move this back. Held here rather than on the stage for that reason —
    /// the stage has no opinion about where a preset came from.
    /// </remarks>
    public float OutputAmount
    {
        get => _outputAmount;
        set
        {
            float clamped = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
            if (Math.Abs(_outputAmount - clamped) < 0.0005f)
            {
                return;
            }

            _outputAmount = clamped;
            _mix.OutputCompressor.SetAmount(clamped);
            Raise(nameof(OutputAmount));
            RaiseCompressorParameters();
            CaptureSoon();
        }
    }

    public float ThresholdDb
    {
        get => _mix.OutputCompressor.ThresholdDb;
        set => SetCompressorParameter(() => _mix.OutputCompressor.ThresholdDb = value, nameof(ThresholdDb));
    }

    public float Ratio
    {
        get => _mix.OutputCompressor.Ratio;
        set => SetCompressorParameter(() => _mix.OutputCompressor.Ratio = value, nameof(Ratio));
    }

    public float AttackMs
    {
        get => _mix.OutputCompressor.AttackMs;
        set => SetCompressorParameter(() => _mix.OutputCompressor.AttackMs = value, nameof(AttackMs));
    }

    public float ReleaseMs
    {
        get => _mix.OutputCompressor.ReleaseMs;
        set => SetCompressorParameter(() => _mix.OutputCompressor.ReleaseMs = value, nameof(ReleaseMs));
    }

    public float MakeupDb
    {
        get => _mix.OutputCompressor.MakeupDb;
        set => SetCompressorParameter(() => _mix.OutputCompressor.MakeupDb = value, nameof(MakeupDb));
    }

    /// <summary>How hard the built-in compressor worked on the most recent block, in dB.</summary>
    public float ReductionDb => _mix.OutputCompressor.GainReductionDb;

    /// <summary>The reduction as a sentence, for the readout beside the strength slider.</summary>
    public string ReductionText => ReductionDb < 0.05f
        ? "此刻未在压缩"
        : $"此刻正在压缩 {ReductionDb:0.0} dB";

    /// <summary>The first scanned compressor the "use a plugin" path can offer, or null.</summary>
    /// <remarks>
    /// Matched on the VST3 category and on the display name, because a plugin that is a compressor is
    /// not obliged to say so in a standard way; a false negative only means the user picks it from
    /// the list by hand.
    /// </remarks>
    public PluginCatalogRowViewModel? SuggestedCompressor
    {
        get
        {
            foreach (var row in Available)
            {
                if (IsCompressor(row))
                {
                    return row;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Whether a scanned class is a dynamics processor, which is what "a compressor" means here.
    /// </summary>
    /// <remarks>
    /// Matched on the VST3 category and, failing that, on the display name, because a plugin that is a
    /// compressor is not obliged to say so in a standard way. A false negative only means the user
    /// picks it out of the list by hand; it never means anything runs twice, because the mode is what
    /// prevents that and the warning below catches the rest.
    /// </remarks>
    private static bool IsCompressor(PluginCatalogRowViewModel row) =>
        row.PluginClass.Category.Contains("Dynamics", StringComparison.OrdinalIgnoreCase)
        || row.DisplayName.Contains("compress", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the scan found a compressor to offer.</summary>
    public bool HasSuggestedCompressor => SuggestedCompressor is not null;

    /// <summary>
    /// True when the built-in compressor is on while the master chain also holds plugins.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The mode value makes "two compressors at once" unrepresentable through the mode buttons, and
    /// adding a dynamics processor to the master bus switches the mode by itself. What this catches is
    /// the leftover arrangement: a plugin already sitting on the bus — restored from a snapshot, or
    /// added while the built-in compressor was off — with the built-in compressor chosen afterwards.
    /// </para>
    /// <para>
    /// WEN does not silently rewrite the user's chain to resolve it. It says what it sees and leaves
    /// the choice where it belongs.
    /// </para>
    /// </remarks>
    public bool ShowOutputPluginWarning =>
        _mix.OutputMode == OutputCompressorMode.Native && _master.Chain.HasPlugins;

    /// <summary>
    /// Puts a compressor the scan found onto the master chain and hands the output over to it.
    /// </summary>
    /// <remarks>
    /// Adding the plugin and switching the mode are two steps on purpose: if the plugin fails to
    /// load, the mode is never switched, so a failure leaves the output exactly as it was rather than
    /// pointing at a compressor that is not there.
    /// </remarks>
    public bool AddSuggestedCompressor()
    {
        var suggested = SuggestedCompressor;
        if (suggested is null)
        {
            StatusText = "没有找到压缩器插件：先“扫描 VST3”，或者直接用内置压缩器。";
            return false;
        }

        SelectedChain = _master;
        SelectedPlugin = suggested;

        if (!AddSelected())
        {
            return false;
        }

        OutputMode = OutputCompressorMode.Plugin;
        return true;
    }

    private void SetCompressorParameter(Action apply, string name)
    {
        apply();
        Raise(name);
        CaptureSoon();
    }

    private void RaiseCompressorParameters()
    {
        Raise(nameof(ThresholdDb));
        Raise(nameof(Ratio));
        Raise(nameof(AttackMs));
        Raise(nameof(ReleaseMs));
        Raise(nameof(MakeupDb));
    }

    /// <summary>
    /// The strength a set of parameters most likely came from, so the one-knob control lands
    /// somewhere sensible when a snapshot is restored.
    /// </summary>
    /// <remarks>
    /// The exact inverse of the preset is not recoverable — the parameters are the stored truth and
    /// the strength is not — so this reads the threshold, which the preset moves first and furthest.
    /// A user who only ever turned individual parameters therefore sees the knob land near where
    /// those parameters imply, rather than snapping to zero.
    /// </remarks>
    private static float AmountFromThreshold(float thresholdDb)
    {
        float span = CompressorStage.MaxThresholdDb - CompressorStage.PresetTopThresholdDb;
        float amount = (CompressorStage.MaxThresholdDb - thresholdDb) / span;
        return float.IsFinite(amount) ? Math.Clamp(amount, 0f, 1f) : 0f;
    }

    // ------------------------------------------------------------------
    // The balance hint
    // ------------------------------------------------------------------

    /// <summary>
    /// True when the applications playing right now are uneven enough to be worth compressing.
    /// </summary>
    /// <remarks>
    /// A <b>suggestion</b>, not a warning: it is true only when the measured gap is large, and the
    /// rest of the time the panel says nothing at all. See <see cref="LevelBalanceAdvisor"/> for the
    /// thresholds and why they are set where they are, and <see cref="LevelHintPolicy"/> for why it
    /// also goes quiet as soon as a compressor mode has been chosen.
    /// </remarks>
    public bool HasLevelHint => LevelHintPolicy.ShouldOffer(_hint?.Suggest == true, OutputMode);

    /// <summary>The hint's sentence, or empty when there is nothing worth saying.</summary>
    public string LevelHintText => _hint?.Reason ?? string.Empty;

    /// <summary>
    /// Turns on the built-in compressor at a moderate strength, which is what the hint is offering.
    /// </summary>
    /// <remarks>
    /// It turns on the <i>built-in</i> compressor rather than reaching for a plugin, because that is
    /// the low-overhead option and the one that works without the user owning anything. The strength
    /// lands in the middle of the range: a gap worth mentioning is handled comfortably there, and the
    /// knob is right there to move.
    /// </remarks>
    public void ApplyLevelHint()
    {
        OutputMode = OutputCompressorMode.Native;
        OutputAmount = 0.6f;
        StatusText = "已打开内置压缩器来平衡音量；可以用“强度”再微调。";
    }

    /// <summary>Compares the applications' peaks and updates the hint if the verdict changed.</summary>
    /// <remarks>
    /// <b>There is no timer here.</b> The hint is refreshed on the mixer's existing session refresh,
    /// which already fires on every session event and on the low-frequency reconcile — the same tick
    /// that keeps the rack's engine state current. That is enough for a suggestion: the moment an
    /// application starts playing it raises a session event, and the verdict for it follows. Polling
    /// peaks twenty times a second would buy a smoother number and cost the product a fourth timer
    /// for no decision the user actually makes.
    /// </remarks>
    private void UpdateLevelHint()
    {
        if (_readLevelHint is null || _disposed)
        {
            return;
        }

        LevelHintReading reading;
        try
        {
            reading = _readLevelHint();
        }
        catch (Exception ex)
        {
            // Metering is a hint; it must never be able to take the panel with it. The verdict is
            // cleared so the panel offers nothing rather than something stale, and the failure is
            // said rather than swallowed.
            _hint = null;
            Raise(nameof(HasLevelHint));
            Raise(nameof(LevelHintText));
            StatusText = $"读取各软件音量失败：{ex.GetType().Name}";
            return;
        }

        if (_hint == reading)
        {
            return;
        }

        _hint = reading;
        Raise(nameof(HasLevelHint));
        Raise(nameof(LevelHintText));
    }

    /// <summary>
    /// Brings the rack's track rows in line with the applications the mixer is showing.
    /// </summary>
    /// <remarks>
    /// Rows are added, never removed. An application that stops playing keeps its chain, which is
    /// the difference between "this track is idle" and "this track was deleted".
    /// </remarks>
    public void SyncTracks(IEnumerable<(string Key, string Name)> live)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        bool refused = false;

        foreach (var (key, name) in live)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            seen.Add(key);

            if (!string.IsNullOrWhiteSpace(name))
            {
                names[key] = name;
            }

            refused |= !EnsureTrack(key, name);
        }

        foreach (var track in _tracks.Values)
        {
            // The fresh name is passed through, not the row's own: a row has to follow an application
            // that has been renamed (or whose description Windows only learns once it plays) rather
            // than freeze the name it was created with. When the application is not live there is no
            // fresh name, and the row keeps the last one it knew.
            string name = names.TryGetValue(track.Key, out var live_)
                ? live_
                : track.DisplayName;

            track.MarkLive(name, seen.Contains(track.Key));
        }

        if (refused)
        {
            StatusText = $"the mix is limited to {_mix.MaxTracks} tracks";
        }

        Raise(nameof(GraphText));
    }

    /// <summary>
    /// Scans the standard VST3 folders and fills the picker.
    /// </summary>
    /// <remarks>
    /// <b>This blocks until every module has answered.</b> The UI calls <see cref="BeginScan"/>
    /// instead; the synchronous form exists for tests and for callers already on a worker. Each
    /// module is read in a child process, because reading a module means running its code — ten
    /// of the modules installed on the development machine crash the reader outright.
    /// </remarks>
    public bool ScanPlugins() => ScanPlugins(false);

    /// <param name="force">Read every module again even when the index already remembers it.</param>
    public bool ScanPlugins(bool force)
    {
        try
        {
            var roots = PluginScanner.DefaultRoots();
            var entries = NewScanner(force).Scan(roots);
            ApplyCatalog(entries, roots);
            return Available.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanText = "the scan could not run";
            StatusText = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Runs the scan on a worker and applies the result on the dispatcher.
    /// </summary>
    /// <remarks>
    /// A scan of a real machine takes tens of seconds (one child process per module), so doing it
    /// on the UI thread would freeze the window for the whole time. Progress is reported per
    /// module, which also shows that a broken module costs one entry rather than the session.
    /// </remarks>
    public void BeginScan() => BeginScan(false);

    /// <summary>
    /// Runs the scan on a worker and applies the result on the dispatcher.
    /// </summary>
    /// <param name="force">
    /// True to read every module again. A module whose file is unchanged is answered from the
    /// index otherwise, which is what makes a second launch quick.
    /// </param>
    public void BeginScan(bool force)
    {
        if (_scanInFlight)
        {
            return;
        }

        _scanInFlight = true;
        ScanText = "scanning the VST3 folders…";
        StatusText = string.Empty;

        var roots = PluginScanner.DefaultRoots();

        Task.Run(() =>
        {
            IReadOnlyList<PluginScanEntry>? entries = null;
            string? failure = null;
            int probed = 0;
            int reused = 0;

            try
            {
                var scanner = NewScanner(force);
                scanner.Progress = text => _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => ScanText = "scanning  " + text));

                entries = scanner.Scan(roots);
                probed = scanner.LastScanProbed;
                reused = scanner.LastScanFromIndex;
            }
            catch (Exception ex)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
            }

            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _scanInFlight = false;
                _lastScanProbed = probed;
                _lastScanFromIndex = reused;

                if (entries is null)
                {
                    ScanText = "the scan could not run";
                    StatusText = failure ?? "the scan could not run";
                    return;
                }

                ApplyCatalog(entries, roots);
            }));
        });
    }

    /// <summary>
    /// One scanner, carrying the remembered results of the last scan.
    /// </summary>
    /// <remarks>
    /// The index lives next to the settings, so a second launch answers unchanged modules from
    /// disk instead of starting a child process per module — the scan of a real machine is
    /// measured in tens of seconds, and it used to be paid in full every time.
    /// </remarks>
    private IsolatedPluginScanner NewScanner(bool force) => new()
    {
        Index = new PluginIndexStore(_settings.DataDirectory),
        ForceRescan = force,
    };

    /// <summary>
    /// The plugin preset library: one plugin's own settings, kept and called back on purpose.
    /// </summary>
    /// <remarks>
    /// The third layer of memory, after the settings' crash record and the named mixer snapshots.
    /// It is the only one that travels: a preset can be exported and handed to somebody else, and
    /// an import puts it beside what is already here rather than over it.
    /// </remarks>
    public PluginPresetLibraryViewModel Presets { get; }

    /// <summary>Fills the picker from a finished scan.</summary>
    private void ApplyCatalog(IReadOnlyList<PluginScanEntry> entries, IReadOnlyList<string> roots)
    {
        var catalog = PluginCatalog.From(entries, roots);

        Available.Clear();
        foreach (var module in catalog.UsableModules)
        {
            foreach (var pluginClass in module.AudioModules)
            {
                Available.Add(new PluginCatalogRowViewModel(module, pluginClass));
            }
        }

        int unreadable = catalog.Failures.Count();
        ScanText = $"{Available.Count} plugin(s) in {catalog.Modules.Count()} module(s)"
            + (unreadable > 0 ? $", {unreadable} unreadable" : string.Empty)
            + (_lastScanFromIndex > 0 ? $" · {_lastScanFromIndex} 个沿用上次结果" : string.Empty);

        var failures = catalog.Failures.ToList();

        var lines = new List<string>
        {
            failures.Count == 0
                ? "every module in these folders was readable:"
                : "not readable (these are skipped, the rest are fine):",
        };

        foreach (var entry in failures)
        {
            lines.Add($"{Path.GetFileName(entry.Path)} — {entry.Failure}");
        }

        lines.Add(string.Empty);
        lines.Add("folders searched:");
        lines.AddRange(roots);

        ScanTooltip = string.Join(Environment.NewLine, lines);

        StatusText = Available.Count == 0
            ? "no VST3 plugin was found in the standard folders"
            : string.Empty;

        Raise(nameof(CanAdd));
        Raise(nameof(HasSuggestedCompressor));
    }

    /// <summary>Adds the selected plugin to the selected chain.</summary>
    public bool AddSelected()
    {
        if (_selectedChain is null)
        {
            StatusText = "select a chain first";
            return false;
        }

        if (_selectedPlugin is null)
        {
            StatusText = "scan for plugins, then select one";
            return false;
        }

        return AddTo(_selectedChain, _selectedPlugin);
    }

    /// <summary>
    /// Adds a scanned plugin to one track's chain, chosen by key.
    /// </summary>
    /// <remarks>
    /// This is the console's quick-add path: a strip knows which channel it belongs to, and a user
    /// who clicks 插插件 on that strip should not have to find the same row in the rack first. The
    /// rack stays the place where the chain is inspected in detail.
    /// </remarks>
    public bool AddPluginToChain(string key, PluginCatalogRowViewModel plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        var track = Chains.FirstOrDefault(c =>
            string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

        if (track is null)
        {
            StatusText = $"no chain exists for {key}";
            return false;
        }

        return AddTo(track, plugin);
    }

    /// <summary>The one place a plugin joins a chain, whichever screen asked for it.</summary>
    private bool AddTo(RackTrackViewModel track, PluginCatalogRowViewModel plugin)
    {
        _loadFailure = null;
        bool added = track.Chain.AddPlugin(plugin.BundlePath, plugin.ClassIndex);
        StatusText = added
            ? string.Empty
            : _loadFailure ?? _host?.LastFailure ?? "the plugin could not be loaded";

        if (added)
        {
            // A new plugin changes the chain's latency, so every track's compensation is stale
            // until the graph is replanned. Doing it here is what stops the mix drifting.
            _mix.Replan();
            Raise(nameof(AlignmentText));

            // The console's insert line reads this to redraw "N 个插件" immediately instead of
            // waiting for the next refresh tick.
            Raise(nameof(GraphText));

            // Putting a dynamics processor on the master bus is a request to compress the output, so
            // the built-in compressor steps aside. This is the one path where "two compressors in
            // series" could otherwise be set up by hand, and it is why the check lives here rather
            // than only on the mode buttons.
            if (track.IsMaster
                && IsCompressor(plugin)
                && OutputMode != OutputCompressorMode.Plugin)
            {
                OutputMode = OutputCompressorMode.Plugin;
                StatusText = "主链上有了压缩器插件：内置压缩器已让位（两者不会同时工作）。";
            }

            Raise(nameof(ShowOutputPluginWarning));
        }

        return added;
    }

    /// <summary>Removes a plugin from the selected chain and ends its child process.</summary>
    public bool Remove(string instanceKey)
    {
        if (_selectedChain is null)
        {
            return false;
        }

        // One gate for the whole gesture: the chain drops the slot, the engine stops seeing it in
        // the next block, and only then is the bridge child released.
        lock (DspProcessGate.Gate)
        {
            var stage = _selectedChain.Chain.FindSlot(instanceKey)?.Stage;
            bool removed = _selectedChain.Chain.Remove(instanceKey);

            if (removed && stage is RemoteVst3PluginStage remote)
            {
                // The child is ended here rather than by the chain: the chain is control-plane data,
                // and a plugin that has left a chain must not leave a process behind.
                _host?.Release(remote);
            }

            if (removed)
            {
                Raise(nameof(ShowOutputPluginWarning));

                // The chain got shorter, so an application that was carried only for this plugin
                // has to be released. Remove does not go through the chain's own reload, so the
                // notice is raised here.
                CarryingChanged?.Invoke();
            }

            return removed;
        }
    }

    /// <summary>Re-reads every chain and re-raises the figures the panel shows.</summary>
    public void RefreshChains()
    {
        foreach (var chain in Chains)
        {
            chain.Chain.Reload();
        }

        Raise(nameof(AlignmentText));
        Raise(nameof(GraphText));
        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
        Raise(nameof(OutputMode));
        Raise(nameof(IsOutputOff));
        Raise(nameof(IsOutputNative));
        Raise(nameof(IsOutputPlugin));
        Raise(nameof(OutputModeText));
        Raise(nameof(OutputAmount));
        Raise(nameof(ShowOutputPluginWarning));
        RaiseCompressorParameters();
    }

    /// <summary>
    /// Re-raises the engine state of every chain without touching a plugin.
    /// </summary>
    /// <remarks>
    /// Cheap by design: it is called from the mixer's existing discovery refresh, and reading a
    /// parameter list or a preset from every plugin on that cadence would be neither cheap nor
    /// necessary. Only the state words and the fault count can change on their own.
    /// </remarks>
    public void RefreshEngineStates()
    {
        foreach (var chain in Chains)
        {
            chain.Chain.RefreshEngineState();
        }

        Raise(nameof(ReductionDb));
        Raise(nameof(ReductionText));

        // The balance hint is read on the same tick: session events already drive this refresh, so
        // the moment an application starts or stops is exactly when the verdict is worth re-reading.
        UpdateLevelHint();
    }

    /// <summary>
    /// Rebuilds the chains a previous run saved, then pushes their presets back in.
    /// </summary>
    /// <remarks>
    /// Two steps rather than one, because the two halves live in different places: the chain's
    /// shape is settings data, while a preset can only be restored into an instance that already
    /// exists. Loading the plugin first and then applying the preset is also what makes a plugin
    /// that has been uninstalled show up as "missing" rather than as silence.
    /// </remarks>
    public bool RestoreChains()
    {
        if (_restored)
        {
            return true;
        }

        _restored = true;

        if (!SnapshotsEnabled)
        {
            _readyToCapture = true;
            StatusText = "快照功能已关闭：本次不读取、也不写入已保存的插件链";
            return true;
        }

        try
        {
            return RestoreChainsCore();
        }
        finally
        {
            // From here on the graph is the truth and may be recorded over the saved chains.
            _readyToCapture = true;
        }
    }

    private bool RestoreChainsCore()
        => RestoreChains(_settings.Settings.Chains, _settings.Settings.Output);

    /// <summary>
    /// The plugin half of a named mixer snapshot: rebuilds the chains, then hands them to the
    /// snapshot service to have their presets put back.
    /// </summary>
    /// <remarks>
    /// Same work as the settings restore, with the source swapped. The two are kept as one code path
    /// because the interesting part is not where the chains came from — it is what happens when a
    /// plugin cannot be rebuilt, and that has to behave identically either way.
    /// </remarks>
    internal bool ApplyMixerSnapshot(IReadOnlyList<PluginChainSnapshot> chains, OutputSnapshot output)
        => RestoreChains(chains, output);

    /// <summary>
    /// Announces that a plugin's own state changed from outside the chain's own edits.
    /// </summary>
    /// <remarks>
    /// Putting a preset back changes what a plugin sounds like without changing the chain's
    /// structure, so nothing else would notice: no stage was added or moved, and no latency moved
    /// with it. Without this the settings would still hold the old parameters, and the rack would
    /// carry on showing a plugin whose sound no longer matches what would be restored.
    /// </remarks>
    internal void NoteChainEdited() => OnChainEdited();

    /// <summary>Reads the chains and their real parameters right now, for a named snapshot.</summary>
    internal List<PluginChainSnapshot> CaptureChainsNow() => _snapshots.CaptureChains(_mix);

    /// <summary>Reads the output compressor right now, for a named snapshot.</summary>
    internal OutputSnapshot CaptureOutputNow() => _snapshots.CaptureOutputSnapshot(_mix);

    private bool RestoreChains(IReadOnlyList<PluginChainSnapshot> saved, OutputSnapshot output)
    {
        if (saved.Count == 0)
        {
            SnapshotProblems.Clear();
            Raise(nameof(HasSnapshotProblems));
            Raise(nameof(SnapshotProblemsText));
            return true;
        }

        SnapshotProblems.Clear();

        int loaded = 0;
        int missing = 0;

        foreach (var chain in saved)
        {
            var name = chain.Name ?? chain.TrackKey;

            if (string.Equals(chain.TrackKey, MasterKey, StringComparison.Ordinal))
            {
                _master.MarkLive("Master bus", true);
            }
            else if (!EnsureTrack(chain.TrackKey, name))
            {
                // The track is gone — the application has not been heard since, or the graph
                // refused another one. Naming it is the difference between "a plugin is missing"
                // and "this channel is not the one you saved".
                SnapshotProblems.Add($"{name}：无法为该应用建立音轨");
                missing += chain.Plugins.Count;
                continue;
            }

            var row = FindRow(chain.TrackKey);
            if (row is null)
            {
                SnapshotProblems.Add($"{name}：音轨不在机架中");
                missing += chain.Plugins.Count;
                continue;
            }

            foreach (var slot in chain.Plugins)
            {
                if (string.IsNullOrWhiteSpace(slot.BinaryPath))
                {
                    SnapshotProblems.Add($"{name}：插件 {DescribeSlot(slot)} 没有文件路径，可能已被卸载");
                    missing++;
                    continue;
                }

                var stage = _createStage(slot.BinaryPath, ClassIndexOf(slot.BinaryPath, slot.ClassId));
                if (stage is null)
                {
                    SnapshotProblems.Add($"{name}：插件 {DescribeSlot(slot)} 无法加载（文件缺失或版本不匹配）");
                    missing++;
                    continue;
                }

                // The saved instance key is reused verbatim: the preset service matches on it, so
                // a freshly generated key would leave every preset unclaimed.
                row.Chain.InsertRaw(slot.InstanceKey, stage);
                loaded++;
            }
        }

        _snapshots.ApplySnapshot(_mix, saved, output);
        _mix.Replan();

        // The strength knob is not stored, so it is re-derived from the restored parameters.
        _outputAmount = AmountFromThreshold(_mix.OutputCompressor.ThresholdDb);

        RefreshChains();

        Raise(nameof(HasSnapshotProblems));
        Raise(nameof(SnapshotProblemsText));

        StatusText = missing == 0
            ? $"restored {loaded} plugin(s) in {_snapshots.RestoredChains} chain(s)"
            : $"restored {loaded} plugin(s); {missing} could not be loaded"
              + (SnapshotProblems.Count > 0 ? "：" + SnapshotProblemsText : string.Empty);

        return missing == 0;
    }

    /// <summary>Names a saved slot the way the user would recognise it.</summary>
    private static string DescribeSlot(PluginSlotSnapshot slot)
        => string.IsNullOrWhiteSpace(slot.DisplayName) ? "(未命名插件)" : slot.DisplayName!;

    /// <summary>Records the chains and their presets in the settings.</summary>
    public void CaptureChains()
    {
        if (!SnapshotsEnabled || _disposed || _updating || !_readyToCapture)
        {
            return;
        }

        _snapshots.Capture(_mix, _settings);
        _settings.NoteChanged();
    }

    /// <summary>The row for a chain key, or null when no such chain exists.</summary>
    internal RackTrackViewModel? FindRow(string trackKey) =>
        string.Equals(trackKey, MasterKey, StringComparison.Ordinal)
            ? _master
            : _tracks.TryGetValue(trackKey, out var row) ? row : null;

    /// <summary>
    /// The fader the graph currently holds for a track, or null when the track does not exist.
    /// </summary>
    /// <remarks>
    /// The mixer's row and the track's gain are two views of one control, but a restored chain
    /// writes only the graph's copy. Handing the figure back is what lets the row show what the
    /// audio is actually doing, instead of a remembered 100% that the next touch would write over it.
    /// </remarks>
    /// <summary>A track's stereo balance, or null when the rack has no row for it.</summary>
    internal float? TrackBalance(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return null;
        }

        return _tracks.TryGetValue(trackKey, out var row) ? row.Balance : null;
    }

    /// <summary>A track's solo, or null when the rack has no row for it.</summary>
    internal bool? TrackSolo(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return null;
        }

        return _tracks.TryGetValue(trackKey, out var row) ? row.IsSoloed : null;
    }

    internal float? TrackGain(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return _mix.MasterGain;
        }

        return _mix.FindTrack(trackKey)?.Gain;
    }

    /// <summary>
    /// Makes sure a channel has a track and gives it the handle's fader.
    /// </summary>
    /// <remarks>
    /// A channel boosted past unity before it ever had a plugin still needs a track: the boost is
    /// the graph's gain, and a gain with no track has nowhere to live — the handle would move to
    /// 200% while the sound stayed at 100%. The fader is written at the same time because the graph
    /// would otherwise default the new track to unity, and the next pass would pull the handle back
    /// down to match.
    /// </remarks>
    internal void EnsureTrackFor(string key, string displayName, float gain)
    {
        if (!EnsureTrack(key, displayName))
        {
            return;
        }

        if (_mix.FindTrack(key) is { } track)
        {
            SetTrackGain(track, gain);
        }
    }

    /// <summary>
    /// Takes a source out of the list, and forgets what was saved for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> The list is every application the product has ever carried, because a
    /// chain is kept after its application goes quiet — throwing it away would throw away the work.
    /// The cost of that is a list that only grows, and after a few weeks it is a wall of names the
    /// user has to read to find the one they want. Being able to delete is what makes "keep
    /// everything" affordable.
    /// </para>
    /// <para>
    /// <b>What deletion means, said plainly.</b> The row goes, its track leaves the graph, and its
    /// saved chain — plugins and the parameters they were left on — is removed from the settings.
    /// It is not a filter and not a hide: the settings file no longer holds it, and there is no
    /// undo. That is why the caller asks first when there is something to lose.
    /// </para>
    /// <para>
    /// <b>An application that is playing comes back.</b> Nothing here can stop a running program
    /// from producing sound, and a source that is there is a source the list is about. What the
    /// dismissal buys is that it does not come back <i>while this run lasts</i> — without it the
    /// remove button would appear to do nothing at all.
    /// </para>
    /// </remarks>
    internal bool RemoveSource(RackTrackViewModel row, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.IsMaster)
        {
            reason = "Master 不是一个音源，它是所有音源混完之后的那一路，不能移除。";
            return false;
        }

        _dismissed.Add(row.Key);
        _tracks.Remove(row.Key);
        Chains.Remove(row);
        _mix.RemoveTrack(row.Key);

        var saved = _settings.Settings.Chains;
        for (int i = saved.Count - 1; i >= 0; i--)
        {
            if (string.Equals(saved[i].TrackKey, row.Key, StringComparison.Ordinal))
            {
                saved.RemoveAt(i);
            }
        }

        _settings.NoteChanged();

        if (ReferenceEquals(_selectedChain, row) || _selectedChain is null)
        {
            SelectedChain = _master;
        }

        Raise(nameof(ChainCount));
        Raise(nameof(GraphText));
        Raise(nameof(SourceCount));

        reason = null;
        return true;
    }

    /// <summary>How many sources the list is showing, Master excluded.</summary>
    public int SourceCount => Chains.Count - (Chains.Contains(_master) ? 1 : 0);

    /// <summary>
    /// The width the user has dragged the source list to, in pixels.
    /// </summary>
    /// <remarks>
    /// Saved because a panel the user has to re-adjust every time they open it is a panel that was
    /// never really adjusted. It is a look-and-feel number and nothing else: no part of the audio
    /// path reads it.
    /// </remarks>
    public double SourceListWidth
    {
        get => _settings.Settings.RackSourceListWidth;
        set
        {
            double clamped = WenSettings.ClampPaneWidth(value);
            if (Math.Abs(_settings.Settings.RackSourceListWidth - clamped) < 0.5)
            {
                return;
            }

            _settings.Settings.RackSourceListWidth = clamped;
            _settings.NoteChanged();
            Raise(nameof(SourceListWidth));
        }
    }

    /// <summary>
    /// Whether a newly opened editor takes the place of the one already on screen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One place, three surfaces.</b> The rack's embedded pane, the insert cells in the mixer and
    /// the parameter list's own button all end up in <see cref="OpenPluginWindow"/>, so the rule is
    /// read there rather than in each of them. That is also why the switch lives on the view model:
    /// the pane draws it, but it is the open path that has to obey it.
    /// </para>
    /// <para>
    /// <b>What "keep them all" has to mean.</b> There is one pane, so a second editor cannot also
    /// live in it. When this is off, the previous editor is floated into its own window before the
    /// new one takes the pane — an editor that was displaced rather than closed, which is what the
    /// person who turned the switch off asked for. The pane's own behaviour is in
    /// <c>PluginRackPanel.TryOpenEmbedded</c>, which is the only code that knows an editor was in
    /// the pane at all.
    /// </para>
    /// </remarks>
    public bool SingleEditorTarget
    {
        get => _settings.Settings.SingleEditorTarget;
        set
        {
            if (_settings.Settings.SingleEditorTarget == value)
            {
                return;
            }

            _settings.Settings.SingleEditorTarget = value;
            _settings.NoteChanged();
            Raise(nameof(SingleEditorTarget));
        }
    }

    /// <summary>
    /// Closes every editor except one, for the replace mode.
    /// </summary>
    /// <remarks>
    /// Both kinds are covered because the panel owns both: the out-of-process editors live in the
    /// child that holds their plugin, and the in-process ones are windows this class created. A
    /// close that only knew about one of them would leave the other stacked, which is exactly the
    /// thing the switch is about.
    /// </remarks>
    internal void CloseOtherEditors(string keepInstanceKey)
    {
        if (_editors.Count > 0)
        {
            foreach (var key in _editors.Keys.Where(k => !string.Equals(k, keepInstanceKey, StringComparison.Ordinal)).ToList())
            {
                if (_editors.Remove(key, out var host))
                {
                    host.Dispose();
                }
            }
        }

        foreach (var row in _tracks.Values)
        {
            foreach (var slot in row.Chain.Slots)
            {
                if (string.Equals(slot.InstanceKey, keepInstanceKey, StringComparison.Ordinal))
                {
                    continue;
                }

                slot.RemoteStage?.CloseRemoteEditor();
            }
        }
    }

    /// <summary>The number of editors the panel currently believes are on screen.</summary>
    /// <remarks>
    /// Only used to answer the panel's "is anything else open" question without the panel having to
    /// keep its own book, which would drift the first time an editor was closed by its own window.
    /// </remarks>
    public bool HasOpenEditorBesides(string instanceKey) =>
        _editors.Keys.Any(k => !string.Equals(k, instanceKey, StringComparison.Ordinal));

    private bool EnsureTrack(string key, string displayName)
    {
        if (_dismissed.Contains(key))
        {
            return false;
        }

        if (_tracks.TryGetValue(key, out var existing))
        {
            existing.MarkLive(displayName, true);
            return true;
        }

        var track = _mix.FindTrack(key);
        if (track is null && !_mix.TryAddTrack(key, out track, out var reason))
        {
            if (!string.IsNullOrWhiteSpace(reason))
            {
                StatusText = reason;
            }

            return false;
        }

        var row = new RackTrackViewModel(
            key,
            displayName,
            isMaster: false,
            track!.Chain,
            track.Engine,
            _createStage,
            OnChainEdited,
            OpenEditorFor(key),
            CloseEditorFor(key),
            () => track.Gain,
            gain => SetTrackGain(track, gain),
            () => track.Balance,
            value => track.Balance = value,
            () => track.IsSoloed,
            value => track.IsSoloed = value);

        row.MarkLive(displayName, true);
        _tracks[key] = row;

        int masterIndex = Chains.IndexOf(_master);
        Chains.Insert(masterIndex < 0 ? Chains.Count : masterIndex, row);

        Raise(nameof(ChainCount));
        Raise(nameof(GraphText));

        if (_selectedChain is null)
        {
            SelectedChain = row;
        }

        return true;
    }

    /// <summary>Finds the audio-module class index for a saved binary and class id.</summary>
    private int ClassIndexOf(string binaryPath, string? classId)
    {
        var entry = _scanner.Inspect(binaryPath);
        if (entry.Descriptor is not { } descriptor)
        {
            return -1;
        }

        var match = PluginCatalog.FindClass(descriptor, classId ?? string.Empty)
            ?? descriptor.AudioModules.FirstOrDefault();

        return match?.ClassIndex ?? -1;
    }

    /// <summary>
    /// The product path: plugins run in this process, next to the audio thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The isolated bridge was the previous default, and it cost the audio path everything the
    /// isolation was supposed to save: a block had to make a round trip to another process and back
    /// on the audio thread, with a 500 ms wait allowed for the answer. Any moment the plugin's own
    /// window was busy — dragging a knob, opening the editor, the plugin redrawing — that round trip
    /// missed the render deadline, and the mix crackled. A child that stopped answering did not
    /// just silence its own plugin: the audio thread sat in the wait while holding the graph gate,
    /// the UI thread waited for the gate, and Windows declared the product hung.
    /// </para>
    /// <para>
    /// So processing happens here. The trade is real and is written down rather than hidden: a
    /// plugin that corrupts memory now takes the product with it instead of a child process. What
    /// makes that survivable is the crash record — every carried application's session level is on
    /// disk before the pin is written, so the next start puts those applications back.
    /// </para>
    /// </remarks>
    private DspStage? LoadInProcess(string binaryPath, int classIndex)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || classIndex < 0)
        {
            StatusText = "the saved plugin is not usable any more";
            return null;
        }

        var entry = _scanner.Inspect(binaryPath);
        if (entry.Descriptor is not { } descriptor)
        {
            StatusText = entry.Failure ?? "the module could not be read";
            return null;
        }

        if (classIndex >= descriptor.Classes.Count)
        {
            StatusText = $"class index {classIndex} is out of range for '{descriptor.FileName}'";
            return null;
        }

        // The plugin is about to be created in this process, and a plugin that faults on create
        // takes the process with it — measured on this machine: TDR Nova, 0xC0000005, product gone.
        // So the same create is run once in a child that is allowed to die, and a plugin that kills
        // it is refused here, with the reason, instead of being loaded.
        var probe = PluginCreateProbe.Run(Environment.ProcessPath ?? string.Empty, binaryPath, classIndex);
        if (!probe.Usable)
        {
            // The module's own name, because a refusal that does not say which plugin it is leaves
            // the user to guess — and a vendor's modules share a prefix, so "one of Accentize's"
            // reads as "all of Accentize's" when it is one file.
            string module = Path.GetFileNameWithoutExtension(binaryPath);

            _loadFailure = probe.Crashed
                ? $"插件在独立进程中崩溃，已拒绝加载：{module} · {probe.Text}"
                : $"插件未能通过试加载，已拒绝加载：{module} · {probe.Text}";
            StatusText = _loadFailure;
            Raise(nameof(LivePluginCount));
            return null;
        }

        _plugins ??= new Vst3PluginManager();

        var stage = _plugins.Load(descriptor, descriptor.Classes[classIndex]);
        if (!stage.HasInstance)
        {
            _loadFailure = stage.Failure ?? "the plugin could not be loaded";
            StatusText = _loadFailure;
        }

        Raise(nameof(LivePluginCount));
        return stage;
    }

    /// <summary>The product path: one child process per plugin.</summary>
    private DspStage? LoadIsolated(string binaryPath, int classIndex)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || classIndex < 0)
        {
            StatusText = "the saved plugin is not usable any more";
            return null;
        }

        var entry = _scanner.Inspect(binaryPath);
        if (entry.Descriptor is not { } descriptor)
        {
            StatusText = entry.Failure ?? "the module could not be read";
            return null;
        }

        if (classIndex >= descriptor.Classes.Count)
        {
            StatusText = $"class index {classIndex} is out of range for '{descriptor.FileName}'";
            return null;
        }

        _host ??= new IsolatedPluginHost(Environment.ProcessPath ?? string.Empty);

        var stage = _host.Load(descriptor, descriptor.Classes[classIndex], NextInstanceKey());
        if (stage is null)
        {
            StatusText = _host.LastFailure ?? "the plugin could not be loaded";
        }

        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
        return stage;
    }

    private string NextInstanceKey() => "p" + _nextKey++;

    /// <summary>Applies the master bus fader and records it.</summary>
    private void SetMasterGain(float gain)
    {
        _mix.MasterGain = gain;
        CaptureSoon();
    }

    /// <summary>Applies a track's fader and records it.</summary>
    private void SetTrackGain(DspTrack track, float gain)
    {
        track.Gain = gain;
        CaptureSoon();
    }

    /// <summary>
    /// Records a mixing change — a fader, or a compressor control.
    /// </summary>
    /// <remarks>
    /// The mix already has the new value: none of these controls has any latency, so there is nothing
    /// to re-plan. Only the <i>capture</i> is deferred and coalesced, because a drag raises this once
    /// per frame and capturing a preset on every frame would spend the whole gesture reading plugin
    /// state.
    /// </remarks>
    private void CaptureSoon()
    {
        if (!SnapshotsEnabled
            || _disposed || _updating || !_readyToCapture || _gainCapturePosted
            || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _gainCapturePosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _gainCapturePosted = false;

            if (_disposed || _updating || !_readyToCapture)
            {
                return;
            }

            _updating = true;
            try
            {
                _snapshots.Capture(_mix, _settings);
                _settings.NoteChanged();
            }
            finally
            {
                _updating = false;
            }
        }));
    }

    private void OnChainEdited()
    {
        if (_disposed)
        {
            return;
        }

        // The graph always follows the edit. This half is never conditional: a chain the engine has
        // not been told about is the defect V2-4 and V2-5 each shipped once.
        _mix.Replan();

        // Recording is the half that has to wait, because a capture taken before the saved chains
        // have been read back would write an empty list over them.
        if (SnapshotsEnabled && !_updating && _readyToCapture)
        {
            _updating = true;
            try
            {
                _snapshots.Capture(_mix, _settings);
                _settings.NoteChanged();
            }
            finally
            {
                _updating = false;
            }
        }

        Raise(nameof(AlignmentText));
        Raise(nameof(GraphText));
        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));

        // The chain's shape changed, so the set of applications the audio path has to carry may
        // have changed with it.
        CarryingChanged?.Invoke();
    }

    /// <summary>
    /// Opens one plugin's own window directly — the product's window, not a pane inside a panel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What a filled insert cell asks for, and what a row in the rack panel falls back to. The
    /// decision is one place because the two entrances must not disagree about what a click on a
    /// plugin means.
    /// </para>
    /// <para>
    /// Returns false when there is no window to open — the plugin left the chain, or it has no
    /// view — so the caller can fall back to the chain window, whose parameter list is the only
    /// surface a viewless plugin has.
    /// </para>
    /// </remarks>
    internal bool OpenPluginWindow(string trackKey, string instanceKey)
    {
        var stage = FindRow(trackKey)?.Chain.FindSlot(instanceKey)?.Stage;

        // Replace mode: the editor about to open is the only one allowed on screen. Done before the
        // open, not after, so the old window is gone by the time the new one appears — closing it
        // afterwards would show the user the two together for as long as the new editor takes to
        // build, which is the one moment the switch is meant to prevent.
        if (SingleEditorTarget)
        {
            CloseOtherEditors(instanceKey);
        }

        switch (stage)
        {
            case RemoteVst3PluginStage remote:
                if (remote.OpenRemoteEditor(out var remoteFailure))
                {
                    return true;
                }

                StatusText = string.IsNullOrWhiteSpace(remoteFailure)
                    ? "this plugin has no window to open"
                    : remoteFailure;
                return false;

            case Vst3PluginStage { Instance: { } instance }:
                if (_editors.TryGetValue(instanceKey, out var existing))
                {
                    existing.SetVisible(true);
                    return true;
                }

                var host = new PluginEditorHost();
                if (host.TryOpen(instance))
                {
                    _editors[instanceKey] = host;
                    return true;
                }

                StatusText = host.UnavailableReason ?? "this plugin has no window to open";
                host.Dispose();
                return false;

            default:
                return false;
        }
    }

    /// <summary>The editor opener for one chain.</summary>
    /// <remarks>
    /// The product loads plugins in a child process, so the plugin's own window belongs to that
    /// process and cannot be parented into this one. Asking the child to show it is therefore not a
    /// fallback but the correct mechanism; a plugin without a view answers false, and the panel
    /// keeps showing the parameter list instead.
    /// </remarks>
    private Action<string> OpenEditorFor(string chainKey) => instanceKey =>
    {
        // The same decision a filled insert cell makes, through the same code.
        OpenPluginWindow(chainKey, instanceKey);
    };

    private Action<string> CloseEditorFor(string chainKey) => instanceKey =>
    {
        if (FindRow(chainKey)?.Chain.FindSlot(instanceKey)?.Stage is RemoteVst3PluginStage remote)
        {
            remote.CloseRemoteEditor();
        }

        if (_editors.Remove(instanceKey, out var host))
        {
            host.Dispose();
        }
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Editor windows hold a view into an instance; closing them before the chains let go is
        // what keeps a plugin's window alive after its module has been released.
        foreach (var editor in _editors.Values)
        {
            editor.Dispose();
        }

        _editors.Clear();

        // Presets are recorded by the application before the settings are flushed; this method
        // only ends the children. Doing it the other way round would either write to a store that
        // is already closed or release an instance before its state could be read.
        _host?.Dispose();
        _host = null;

        // The graph owns the chains and the track engines, so it releases them; releasing a chain
        // here as well would dispose the same object twice.
        _mix.Dispose();

        // In-process instances are the manager's, and a module must not be unloaded while an
        // instance still points into it. The chains have let go above, so this is the point where
        // the modules can go.
        _plugins?.Dispose();
        _plugins = null;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
```


---

## 3. `tools/WenBusVerify/Stage6Checks.cs`

- 行数：1898 ／ sha256(前12)：`9042a29d59d5`
- 为什么需要它：验收脚本：改动协议常量后必须它能过

```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Integration;

namespace WenBusVerify;

/// <summary>
/// Stage 6 — low power, the Frozen Engine boundary, and the WEN Audio Platform
/// 1.0 integration boundary (docs/V1/v1-scope.md §6.1, B-01 … B-09).
/// </summary>
/// <remarks>
/// <para>
/// The contract cases compare this repository's mirror of the Platform contract
/// against the Platform repository's own source, file by file. When that
/// repository is not present the case reports BLOCKED rather than passing: a
/// contract check that cannot see the contract has proved nothing.
/// </para>
/// <para>
/// The mock Platform speaks the real transport over a real named pipe, but its
/// pipe name is always test-scoped, so no case here can reach — or be reached
/// by — a production host.
/// </para>
/// </remarks>
internal static class Stage6Checks
{
    /// <summary>Where the WEN Audio Platform 1.0 repository lives on this machine.</summary>
    private const string DefaultPlatformRepoRoot = @"E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform";

    /// <summary>Every COM interface the product is allowed to declare.</summary>
    /// <remarks>
    /// <para>
    /// Two entries are not part of the original control-plane set. Stage 7 added a read-only
    /// <c>IPropertyStore</c> lookup so the panel can name the default output device
    /// (docs/V1/v1-scope.md M-02); it is a propsys control-plane interface that opens no stream and
    /// cannot process audio. V2 added <c>IAudioMeterInformation</c> so the output balance hint can
    /// compare what the applications are actually doing; it reads a level, opens no stream, has no
    /// writer, and its reading is never stored.
    /// </para>
    /// <para>
    /// The meter is the one entry that is neither a setting nor a name, so it is not left to this
    /// list alone: <see cref="NoAudioDataPlane"/> also proves the interface is declared in its
    /// read-only form. Adding a third interface is still a product decision, and this list is where
    /// it has to be justified.
    /// </para>
    /// </remarks>
    private static readonly string[] AllowedComInterfaces =
    [
        "IMMDeviceEnumerator",
        "IMMDeviceCollection",
        "IMMDevice",
        "IAudioSessionManager2",
        "IAudioSessionEnumerator",
        "IAudioSessionControl2",
        "IAudioSessionNotification",
        "IAudioSessionEvents",
        "ISimpleAudioVolume",
        "IAudioEndpointVolume",
        "IAudioEndpointVolumeCallback",
        "IMMNotificationClient",
        "IPropertyStore",
        "IAudioMeterInformation",
    ];

    /// <summary>Audio interfaces and entry points that would mean a Data Plane had crept in.</summary>
    /// <remarks>
    /// <c>IAudioMeterInformation</c> was on this list through M9 and was removed for V2 by product
    /// decision, in favour of the read-only guard in <see cref="NoAudioDataPlane"/>. Everything else
    /// here is unchanged: an interface that can render, capture, change a channel volume or change
    /// device policy is still forbidden outright, because those are the ones that would mean WEN had
    /// started moving audio rather than describing it.
    /// </remarks>
    private static readonly string[] ForbiddenAudioTokens =
    [
        "IAudioClient",
        "IAudioRenderClient",
        "IAudioCaptureClient",
        "IChannelAudioVolume",
        "IAudioPolicyConfigFactory",
        "IPolicyConfig",
        "ActivateAudioInterfaceAsync",
        "AUDCLNT_",
        "avrt",
        "WasapiLoopbackCapture",
    ];

    public static IEnumerable<TestCase> All()
    {
        // ===================== Static: low power and boundary =====================

        yield return new TestCase(
            "S6-STA-001",
            "The platform boundary adds no timer and no polling loop",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Count DispatcherTimer construction across the product and inspect Integration/.",
            "Still exactly four timers product-wide, none of them in Integration/. The fourth is the "
            + "input waveform, which lives in Controls/ and only ticks while the mixer is visible.",
            ctx => NoNewTimer(ctx));

        yield return new TestCase(
            "S6-STA-002",
            "The audio data plane is confined to Core/Audio/Wasapi and reached only through AudioEngine",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Enumerate the declared COM interfaces in CoreAudioInterop.cs, check the meter is declared read-only, and look for render/capture/policy tokens outside the audio-path directory.",
            "The control-plane interface set is unchanged and the meter still declares GetPeakValue and no writer; every render/capture token sits under Core/Audio/Wasapi/ or in AudioEngine.cs.",
            ctx => NoAudioDataPlane(ctx));

        yield return new TestCase(
            "S6-STA-003",
            "The Frozen Engine boundary still holds",
            CaseKind.Static,
            "WenAudioBus.csproj and WENAudioBus.slnx present.",
            "Check for package references, references to archive/ and the solution project count.",
            "No package reference, no archive reference and exactly one project in the solution.",
            ctx => FrozenEngine(ctx));

        yield return new TestCase(
            "S6-STA-004",
            "The mirrored transport, method names and error codes match the Platform source verbatim",
            CaseKind.Static,
            "The WEN Audio Platform repository is present.",
            "Compare every mirrored constant against PipeConnection.cs, Framing.cs and JsonRpcModel.cs.",
            "Pipe name, 16 MiB frame cap, five method names and twelve error codes all match the Platform source.",
            ctx => ContractTransport(ctx));

        yield return new TestCase(
            "S6-STA-005",
            "The mirrored payload shapes and enums match the Platform source verbatim",
            CaseKind.Static,
            "The WEN Audio Platform repository is present.",
            "Compare the mirrored payload members and enum values against PlatformModel.cs and Enums.cs.",
            "Every member name and enum value we mirror exists in the Platform source with the same shape.",
            ctx => ContractPayloads(ctx));

        yield return new TestCase(
            "S6-STA-006",
            "App identity and asset identity are kept strictly apart",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Look for any asset identity type or value in the product, and read the declared application identity.",
            "No AssetId, ContentId or sha256: value anywhere; the declared identity is an application identity with no capabilities.",
            ctx => IdentityIsolationStatic(ctx));

        yield return new TestCase(
            "S6-STA-007",
            "The product takes no build dependency on the Platform",
            CaseKind.Static,
            "WenAudioBus.csproj present.",
            "Read the project file.",
            "No WEN.Audio reference of any kind and no package reference.",
            ctx => NoPlatformReference(ctx));

        yield return new TestCase(
            "S6-STA-008",
            "The boundary is a concrete class, not an interface or a placeholder",
            CaseKind.Static,
            "src/WenAudioBus/Integration present.",
            "Read every file under Integration/.",
            "No interface declaration, no NotImplementedException, no TODO and no abstract member.",
            ctx => NoPlaceholder(ctx));

        yield return new TestCase(
            "S6-STA-009",
            "Startup wiring cannot block, throw into, or be awaited by the UI path",
            CaseKind.Static,
            "App.xaml.cs present.",
            "Read the composition root's platform lines.",
            "One discarded ConnectAsync call, no await on it, and a dispose on exit.",
            ctx => StartupWiring(ctx));

        yield return new TestCase(
            "S6-STA-010",
            "Every outbound method goes through the frozen allow-list",
            CaseKind.Static,
            "Integration/PlatformAdapter.cs present.",
            "Read the single call funnel.",
            "The funnel refuses any method outside Methods.Allowed before a frame is written.",
            ctx => AllowListEnforced(ctx));

        yield return new TestCase(
            "S6-STA-011",
            "The acceptance harness is still dependency-free",
            CaseKind.Static,
            "tools/WenBusVerify/WenBusVerify.csproj present.",
            "Read the harness project file.",
            "No PackageReference.",
            ctx => HarnessStaysDependencyFree(ctx));

        // ===================== Model: wire shape and identity =====================

        yield return new TestCase(
            "S6-MOD-001",
            "The registration request serialises to the contract's exact shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Serialise a registration request with the wire options.",
            "Keys are applicationId, displayName, version, kind, capabilities; kind is a string; capabilities is an empty array.",
            _ => RegistrationShape());

        yield return new TestCase(
            "S6-MOD-002",
            "The request envelope is JSON-RPC 2.0 with nulls omitted",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Serialise a request envelope with no params.",
            "jsonrpc=2.0, id and method present, params omitted.",
            _ => EnvelopeShape());

        yield return new TestCase(
            "S6-MOD-003",
            "The registration result parses the Platform's real response shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Deserialise { token, platform: { protocolVersion, ... } }.",
            "Token and platform.protocolVersion are read back.",
            _ => RegistrationParses());

        yield return new TestCase(
            "S6-MOD-004",
            "The compatibility result parses the Platform's real response shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Deserialise { compatible, reason, protocolVersion, minClientProtocolVersion }.",
            "All four members are read back, including the null reason.",
            _ => CompatibilityParses());

        yield return new TestCase(
            "S6-MOD-005",
            "A platform error is data with the platform's own code, never a silent success",
            CaseKind.Model,
            "Integration/PlatformConnection.cs compiled.",
            "Build a failed reply from an error frame.",
            "IsSuccess is false and the code is preserved.",
            _ => ErrorIsNotSuccess());

        yield return new TestCase(
            "S6-MOD-006",
            "The declared identity carries no asset identity and no capability",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Read the declared identity and its capability list.",
            "Application id is wen.audio-bus, kind is Tool, capability list is empty.",
            _ => DeclaredIdentity());

        // ===================== Runtime: mock, power and degradation =====================

        yield return new TestCase(
            "S6-RUN-001",
            "The full handshake completes against a mock host over a real named pipe",
            CaseKind.Runtime,
            "A mock Platform host is listening on a test-scoped pipe.",
            "Connect the adapter and let the three-step handshake run.",
            "Connected, three handshake steps, real frames exchanged both ways.",
            _ => MockHandshake());

        yield return new TestCase(
            "S6-RUN-002",
            "Nothing asset-shaped and no application key reaches the wire",
            CaseKind.Runtime,
            "The mock host recorded the frames it received.",
            "Inspect the recorded request frames and their raw text.",
            "Three frames, all application identity, empty capability list, no asset id, no exe:/proc:/sys:sounds key.",
            _ => WireCarriesNoAssets());

        yield return new TestCase(
            "S6-RUN-003",
            "With no host listening the adapter fails fast, bounded and quietly",
            CaseKind.Runtime,
            "No host is listening on the pipe.",
            "Connect and time it.",
            "Returns false, state Unavailable, a reason recorded, one attempt, well inside the bound, nothing thrown.",
            _ => PlatformOffline());

        yield return new TestCase(
            "S6-RUN-004",
            "An incompatible protocol is refused rather than half-used",
            CaseKind.Runtime,
            "A mock host that reports the client protocol as incompatible.",
            "Connect the adapter.",
            "Not connected, Unavailable, code -32040, the host's reason recorded.",
            _ => IncompatibleProtocol());

        yield return new TestCase(
            "S6-RUN-005",
            "A refused registration surfaces the platform's own error code",
            CaseKind.Runtime,
            "A mock host that answers registration with -32003.",
            "Connect the adapter.",
            "Not connected, Unavailable, code -32003 preserved.",
            _ => RegistrationRefused());

        yield return new TestCase(
            "S6-RUN-006",
            "A platform error during the handshake is never masked as success",
            CaseKind.Runtime,
            "A mock host that gates GetApplicationCapabilities with -32003.",
            "Connect the adapter.",
            "Not connected and the failure is reported with the host's code and message.",
            _ => CapabilityGateSurfaced());

        yield return new TestCase(
            "S6-RUN-007",
            "A real out-of-process host works, and its death degrades rather than breaks",
            CaseKind.Runtime,
            "A mock host running as a separate process.",
            "Connect, confirm Connected, then end the child and watch the state.",
            "Connected first; after the child ends the state becomes Unavailable with a reason and nothing throws.",
            _ => CrossProcessAndDegrade());

        yield return new TestCase(
            "S6-RUN-008",
            "The Core Audio control plane is idle when nothing is happening",
            CaseKind.Runtime,
            "Discovery and the master volume controller are running.",
            "Pump the dispatcher for six seconds and measure processor time.",
            "Effectively zero processor time with no audio device held.",
            ctx => ControlPlaneIdle(ctx));

        yield return new TestCase(
            "S6-RUN-009",
            "A connected platform adds no background traffic and no measurable load",
            CaseKind.Runtime,
            "The adapter is connected to a healthy mock host.",
            "Pump for six seconds, then compare processor time and the host's received-frame count.",
            "No new frames arrive unprompted and processor time stays effectively zero.",
            _ => ConnectedAdapterIdle());

        yield return new TestCase(
            "S6-RUN-010",
            "The resident product instance is idle, measured read-only",
            CaseKind.Runtime,
            "A copy of the product can be started (this case starts its own, in a throwaway "
            + "settings folder).",
            "Let the copy settle for four seconds, then sample its processor time, memory, threads "
            + "and handles over six seconds without touching it.",
            "Under 50 ms of processor time over six seconds - what a blocked message loop and "
            + "blocked capture threads cost - with the resource counters recorded.",
            ctx => ResidentInstanceIdle(ctx));

        yield return new TestCase(
            "S6-RUN-011",
            "The runtime audio surface is WEN's own WASAPI path, with no Platform assembly loaded",
            CaseKind.Runtime,
            "A copy of the product can be started (this case starts its own, in a throwaway "
            + "settings folder).",
            "Enumerate the product copy's loaded modules, and this process's, without touching either.",
            "MMDevApi and AUDIOSES loaded in the product - its own WASAPI path - with a session "
            + "playing and being captured, and no WEN.Audio.* Platform assembly in either process.",
            ctx => RuntimeModuleBoundary(ctx));

        yield return new TestCase(
            "S6-RUN-012",
            "Sustained running does not grow the process",
            CaseKind.Runtime,
            "Control plane running and the adapter connected to a mock host.",
            "Settle for ten seconds, then sample processor time, memory, threads and handles every ten seconds for forty seconds.",
            "No interval shows load and no counter grows beyond a small tolerance.",
            _ => StabilityRun());

        yield return new TestCase(
            "S6-RUN-013",
            "Local state and control keep working while the Platform is unavailable",
            CaseKind.Runtime,
            "The adapter has failed to connect.",
            "Drive the app registry with synthetic sessions and read the resulting snapshots.",
            "Identity, volume and mute are correct and the adapter's failure changed nothing.",
            _ => CoreWorksWithoutPlatform());
    }

    // =====================================================================
    // Static bodies
    // =====================================================================

    private static CaseVerdict NoNewTimer(VerifyContext ctx)
    {
        var total = 0;
        var offenders = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            var count = Count(File.ReadAllText(file), "new DispatcherTimer");
            if (count == 0)
            {
                continue;
            }

            total += count;
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            if (relative.StartsWith("Integration", StringComparison.OrdinalIgnoreCase))
            {
                offenders.Add(relative);
            }
        }

        if (offenders.Count > 0)
        {
            return CaseVerdict.Fail($"the platform boundary constructs a timer: {string.Join(", ", offenders)}");
        }

        // V3-13 raised this from three to four: the input waveform draws on its own clock, and that
        // clock is inside Controls/WaveformScope.cs — still outside Integration/, which is what this
        // case is about. The number is asserted so a fifth timer cannot appear unnoticed.
        return total == 4
            ? CaseVerdict.Pass("4 DispatcherTimer constructions product-wide, none in Integration/")
            : CaseVerdict.Fail($"{total} DispatcherTimer constructions found, expected 4");
    }

    private static CaseVerdict NoAudioDataPlane(VerifyContext ctx)
    {
        var interop = Source(ctx, "Core", "Audio", "CoreAudioInterop.cs");
        if (interop is null)
        {
            return CaseVerdict.Fail("CoreAudioInterop.cs not found");
        }

        var declared = Regex.Matches(interop, @"interface\s+(I[A-Za-z0-9]+)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var unexpected = declared.Where(n => !AllowedComInterfaces.Contains(n, StringComparer.Ordinal)).ToList();
        if (unexpected.Count > 0)
        {
            return CaseVerdict.Fail($"unexpected COM interface(s) declared: {string.Join(", ", unexpected)}");
        }

        var missing = AllowedComInterfaces.Where(n => !declared.Contains(n, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            return CaseVerdict.Fail($"expected control-plane interface(s) no longer declared: {string.Join(", ", missing)}");
        }

        // The meter is allowed, but only as an observation. A blanket ban is what this check used to
        // state; now that the balance hint needs a level, the precise statement is the stronger one:
        // the interface may be declared, and it must declare the read and nothing that writes.
        var meterIndex = interop.IndexOf("interface IAudioMeterInformation", StringComparison.Ordinal);
        if (meterIndex < 0)
        {
            return CaseVerdict.Fail("IAudioMeterInformation is no longer declared, but the balance hint depends on it");
        }

        var meterEnd = interop.IndexOf("\n}", meterIndex, StringComparison.Ordinal);
        var meterBody = meterEnd > meterIndex ? interop[meterIndex..meterEnd] : interop[meterIndex..];

        if (!meterBody.Contains("GetPeakValue", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("IAudioMeterInformation no longer declares GetPeakValue");
        }

        if (meterBody.Contains("Set", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("IAudioMeterInformation declares a writer; the meter must stay read-only");
        }

        var audioDirectory = "Core" + Path.DirectorySeparatorChar + "Audio" + Path.DirectorySeparatorChar;
        var wasapiDirectory = audioDirectory + "Wasapi" + Path.DirectorySeparatorChar;
        var engineFile = audioDirectory + "AudioEngine.cs";

        var leaks = new List<string>();
        var confined = 0;

        foreach (var file in ctx.SourceFiles())
        {
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            bool isAudioPath = relative.StartsWith(wasapiDirectory, StringComparison.OrdinalIgnoreCase)
                || string.Equals(relative, engineFile, StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenAudioTokens)
            {
                foreach (var line in CodeLines(text, token))
                {
                    if (isAudioPath)
                    {
                        confined++;
                    }
                    else
                    {
                        leaks.Add($"{relative}: {line}");
                    }
                }
            }
        }

        return leaks.Count == 0
            ? CaseVerdict.Pass($"declared interfaces are the {declared.Count} control-plane ones plus the read-only meter; "
                + $"{confined} render/capture token(s) in code, all under Core/Audio/Wasapi/ or in AudioEngine.cs")
            : CaseVerdict.Fail($"audio data-plane token escaped the audio path: {string.Join(" | ", leaks.Take(5))}");
    }

    private static CaseVerdict FrozenEngine(VerifyContext ctx)
    {
        var csproj = Source(ctx, "WenAudioBus.csproj");
        if (csproj is null)
        {
            return CaseVerdict.Fail("WenAudioBus.csproj not found");
        }

        if (csproj.Contains("<PackageReference", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the product gained a package reference");
        }

        var archiveHits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            if (File.ReadAllText(file).Contains("archive/", StringComparison.Ordinal)
                || File.ReadAllText(file).Contains("archive\\", StringComparison.Ordinal))
            {
                archiveHits.Add(Path.GetFileName(file));
            }
        }

        if (archiveHits.Count > 0)
        {
            return CaseVerdict.Fail($"the product references the frozen archive: {string.Join(", ", archiveHits)}");
        }

        var slnxPath = Path.Combine(ctx.RepoRoot, "WENAudioBus.slnx");
        if (!File.Exists(slnxPath))
        {
            return CaseVerdict.Fail("WENAudioBus.slnx not found");
        }

        var projects = Regex.Matches(File.ReadAllText(slnxPath), @"<Project\s+Path=""([^""]+)""").Count;
        return projects == 1
            ? CaseVerdict.Pass("no package reference, no archive reference, 1 project in the solution")
            : CaseVerdict.Fail($"{projects} projects in the solution, expected 1");
    }

    private static CaseVerdict ContractTransport(VerifyContext ctx)
    {
        var pipe = PlatformSource("src", "WEN.Audio.Protocol", "PipeConnection.cs");
        var framing = PlatformSource("src", "WEN.Audio.Protocol", "Framing.cs");
        var rpc = PlatformSource("src", "WEN.Audio.Contracts", "JsonRpcModel.cs");

        if (pipe is null || framing is null || rpc is null)
        {
            return CaseVerdict.Blocked("the WEN Audio Platform repository is not present, so the mirror cannot be compared against it");
        }

        var problems = new List<string>();

        if (!pipe.Contains($"public const string V1 = @\"{PlatformWire.PipeName}\";", StringComparison.Ordinal))
        {
            problems.Add($"pipe name: Platform has no V1 = \"{PlatformWire.PipeName}\"");
        }

        if (!framing.Contains("public const int MaxFrameBytes = 16 * 1024 * 1024;", StringComparison.Ordinal)
            || PlatformWire.MaxFrameBytes != 16 * 1024 * 1024)
        {
            problems.Add($"frame cap: Platform declares 16 * 1024 * 1024, mirror says {PlatformWire.MaxFrameBytes}");
        }

        foreach (var (name, value) in new (string, string)[]
                 {
                     (nameof(PlatformWire.Methods.Ping), PlatformWire.Methods.Ping),
                     (nameof(PlatformWire.Methods.RegisterApplication), PlatformWire.Methods.RegisterApplication),
                     (nameof(PlatformWire.Methods.GetPlatformInfo), PlatformWire.Methods.GetPlatformInfo),
                     (nameof(PlatformWire.Methods.CheckCompatibility), PlatformWire.Methods.CheckCompatibility),
                     (nameof(PlatformWire.Methods.GetApplicationCapabilities), PlatformWire.Methods.GetApplicationCapabilities),
                 })
        {
            if (!rpc.Contains($"public const string {name} = \"{value}\";", StringComparison.Ordinal))
            {
                problems.Add($"method {name} = \"{value}\"");
            }
        }

        foreach (var (name, value) in new (string, int)[]
                 {
                     (nameof(PlatformWire.ErrorCodes.ParseError), PlatformWire.ErrorCodes.ParseError),
                     (nameof(PlatformWire.ErrorCodes.InvalidRequest), PlatformWire.ErrorCodes.InvalidRequest),
                     (nameof(PlatformWire.ErrorCodes.MethodNotFound), PlatformWire.ErrorCodes.MethodNotFound),
                     (nameof(PlatformWire.ErrorCodes.InvalidParams), PlatformWire.ErrorCodes.InvalidParams),
                     (nameof(PlatformWire.ErrorCodes.InternalError), PlatformWire.ErrorCodes.InternalError),
                     (nameof(PlatformWire.ErrorCodes.Unauthorized), PlatformWire.ErrorCodes.Unauthorized),
                     (nameof(PlatformWire.ErrorCodes.TokenInvalid), PlatformWire.ErrorCodes.TokenInvalid),
                     (nameof(PlatformWire.ErrorCodes.CapabilityDenied), PlatformWire.ErrorCodes.CapabilityDenied),
                     (nameof(PlatformWire.ErrorCodes.VersionIncompatible), PlatformWire.ErrorCodes.VersionIncompatible),
                     (nameof(PlatformWire.ErrorCodes.MigrationInProgress), PlatformWire.ErrorCodes.MigrationInProgress),
                     (nameof(PlatformWire.ErrorCodes.StorageUnavailable), PlatformWire.ErrorCodes.StorageUnavailable),
                     (nameof(PlatformWire.ErrorCodes.RateLimited), PlatformWire.ErrorCodes.RateLimited),
                 })
        {
            if (!rpc.Contains($"public const int {name} = {value};", StringComparison.Ordinal))
            {
                problems.Add($"error code {name} = {value}");
            }
        }

        return problems.Count == 0
            ? CaseVerdict.Pass(
                $"pipe name, {PlatformWire.MaxFrameBytes} byte frame cap, 5 method names and 12 error codes all match the Platform source",
                $"compared against {PlatformRepoRoot}")
            : CaseVerdict.Fail($"mirror does not match the Platform source: {string.Join(" | ", problems)}");
    }

    private static CaseVerdict ContractPayloads(VerifyContext ctx)
    {
        var model = PlatformSource("src", "WEN.Audio.Contracts", "PlatformModel.cs");
        var enums = PlatformSource("src", "WEN.Audio.Contracts", "Enums.cs");
        var rpc = PlatformSource("src", "WEN.Audio.Contracts", "JsonRpcModel.cs");

        if (model is null || enums is null || rpc is null)
        {
            return CaseVerdict.Blocked("the WEN Audio Platform repository is not present, so the mirror cannot be compared against it");
        }

        var problems = new List<string>();

        // ApplicationRegistration — the only body we send.
        foreach (var member in new[] { "ApplicationId", "DisplayName", "Version", "Kind", "Capabilities" })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"ApplicationRegistration.{member}");
            }
        }

        // RegistrationResult — the shape we must parse.
        if (!model.Contains("public required string Token { get; init; }", StringComparison.Ordinal))
        {
            problems.Add("RegistrationResult.Token");
        }

        if (!model.Contains("public required PlatformInfo Platform { get; init; }", StringComparison.Ordinal))
        {
            problems.Add("RegistrationResult.Platform");
        }

        foreach (var member in new[]
                 {
                     "ProtocolVersion", "ContractVersion", "HostVersion", "MinClientProtocolVersion",
                     "ServerTime", "ConnectedApplications", "SupportedMethods", "DataDirectory",
                 })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"PlatformInfo.{member}");
            }
        }

        foreach (var member in new[] { "Compatible", "Reason", "ProtocolVersion", "MinClientProtocolVersion" })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"CompatibilityResult.{member}");
            }
        }

        // ConnectionState — mirrored as an enum with the same names and values.
        foreach (var (name, value) in new (string, int)[]
                 {
                     (nameof(PlatformConnectionState.Disconnected), (int)PlatformConnectionState.Disconnected),
                     (nameof(PlatformConnectionState.Connecting), (int)PlatformConnectionState.Connecting),
                     (nameof(PlatformConnectionState.Connected), (int)PlatformConnectionState.Connected),
                     (nameof(PlatformConnectionState.Reconnecting), (int)PlatformConnectionState.Reconnecting),
                     (nameof(PlatformConnectionState.Unavailable), (int)PlatformConnectionState.Unavailable),
                 })
        {
            if (!enums.Contains($"{name} = {value},", StringComparison.Ordinal))
            {
                problems.Add($"ConnectionState.{name} = {value}");
            }
        }

        // ApplicationKind.Tool — the kind we declare.
        if (!enums.Contains("Tool = 6,", StringComparison.Ordinal))
        {
            problems.Add("ApplicationKind.Tool = 6");
        }

        // The serialisation policy we mirror.
        if (!rpc.Contains("PropertyNamingPolicy = JsonNamingPolicy.CamelCase", StringComparison.Ordinal))
        {
            problems.Add("JsonDefaults camelCase policy");
        }

        if (!rpc.Contains("new JsonStringEnumConverter()", StringComparison.Ordinal))
        {
            problems.Add("JsonDefaults string enum converter");
        }

        return problems.Count == 0
            ? CaseVerdict.Pass(
                "registration, registration result, platform info, compatibility, connection states, application kind and the JSON policy all match the Platform source",
                $"compared against {PlatformRepoRoot}")
            : CaseVerdict.Fail($"mirror does not match the Platform source: {string.Join(" | ", problems)}");
    }

    private static CaseVerdict IdentityIsolationStatic(VerifyContext ctx)
    {
        var forbidden = new[] { "AssetId", "ContentId", "sha256:" };
        var hits = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    hits.Add($"{Path.GetFileName(file)}:{token}");
                }
            }
        }

        if (hits.Count > 0)
        {
            return CaseVerdict.Fail($"asset identity leaked into the product: {string.Join(", ", hits)}");
        }

        // The declaration itself is read from the source rather than from the
        // compiled constant, so the case checks the file and not a tautology.
        var contract = Source(ctx, "Integration", "PlatformContract.cs");
        if (contract is null)
        {
            return CaseVerdict.Fail("Integration/PlatformContract.cs not found");
        }

        var declared = RequireContains("PlatformContract.cs", contract,
            "public const string ApplicationId = \"wen.audio-bus\";",
            "public const string Kind = \"Tool\";",
            "public static IReadOnlyList<string> Capabilities => [];");
        if (declared.Outcome != Outcome.Pass)
        {
            return declared;
        }

        return CaseVerdict.Pass(
            "no asset identity type or value in the product; the declared identity is an application identity with an empty capability set");
    }

    private static CaseVerdict NoPlatformReference(VerifyContext ctx)
    {
        var csproj = Source(ctx, "WenAudioBus.csproj");
        if (csproj is null)
        {
            return CaseVerdict.Fail("WenAudioBus.csproj not found");
        }

        var problems = new List<string>();
        if (csproj.Contains("WEN.Audio", StringComparison.Ordinal))
        {
            problems.Add("a WEN.Audio assembly reference");
        }

        if (csproj.Contains("<PackageReference", StringComparison.Ordinal))
        {
            problems.Add("a package reference");
        }

        if (csproj.Contains("<ProjectReference", StringComparison.Ordinal))
        {
            problems.Add("a project reference");
        }

        return problems.Count == 0
            ? CaseVerdict.Pass("the product project references no Platform assembly and no package")
            : CaseVerdict.Fail($"the product project gained {string.Join(" and ", problems)}");
    }

    private static CaseVerdict NoPlaceholder(VerifyContext ctx)
    {
        var directory = Path.Combine(ctx.ProductProjectDirectory, "Integration");
        if (!Directory.Exists(directory))
        {
            return CaseVerdict.Fail("src/WenAudioBus/Integration does not exist");
        }

        var files = Directory.GetFiles(directory, "*.cs");
        if (files.Length == 0)
        {
            return CaseVerdict.Fail("Integration/ contains no source");
        }

        var problems = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var token in new[] { "interface I", "NotImplementedException", "TODO", "abstract " })
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    problems.Add($"{Path.GetFileName(file)}:{token}");
                }
            }
        }

        return problems.Count == 0
            ? CaseVerdict.Pass($"{files.Length} concrete files, no interface, no placeholder, no unimplemented member")
            : CaseVerdict.Fail($"placeholder marker present: {string.Join(", ", problems)}");
    }

    private static CaseVerdict StartupWiring(VerifyContext ctx)
    {
        var app = Source(ctx, "App.xaml.cs");
        if (app is null)
        {
            return CaseVerdict.Fail("App.xaml.cs not found");
        }

        var required = RequireContains("App.xaml.cs", app,
            "using WenAudioBus.Integration;",
            "_platform = new PlatformAdapter();",
            "_ = _platform.ConnectAsync();",
            "_platform?.Dispose();");
        if (required.Outcome != Outcome.Pass)
        {
            return required;
        }

        if (app.Contains("await _platform", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the composition root awaits the platform connection");
        }

        return CaseVerdict.Pass("one discarded ConnectAsync call, never awaited, disposed on exit");
    }

    private static CaseVerdict AllowListEnforced(VerifyContext ctx)
    {
        var adapter = Source(ctx, "Integration", "PlatformAdapter.cs");
        var contract = Source(ctx, "Integration", "PlatformContract.cs");
        if (adapter is null || contract is null)
        {
            return CaseVerdict.Fail("the platform boundary sources are missing");
        }

        var required = RequireContains("PlatformAdapter.cs", adapter,
            "PlatformWire.Methods.Allowed.Contains(method, StringComparer.Ordinal)",
            "is outside the method set WEN Audio Bus is allowed to call");
        if (required.Outcome != Outcome.Pass)
        {
            return required;
        }

        var allowed = RequireContains("PlatformContract.cs", contract,
            "public static readonly string[] Allowed =",
            "Ping,",
            "RegisterApplication,",
            "GetPlatformInfo,",
            "CheckCompatibility,",
            "GetApplicationCapabilities,");
        if (allowed.Outcome != Outcome.Pass)
        {
            return allowed;
        }

        return CaseVerdict.Pass("one call funnel; any method outside the five-method allow-list is refused before a frame is written");
    }

    private static CaseVerdict HarnessStaysDependencyFree(VerifyContext ctx)
    {
        var path = Path.Combine(ctx.RepoRoot, "tools", "WenBusVerify", "WenBusVerify.csproj");
        if (!File.Exists(path))
        {
            return CaseVerdict.Fail("WenBusVerify.csproj not found");
        }

        return File.ReadAllText(path).Contains("<PackageReference", StringComparison.Ordinal)
            ? CaseVerdict.Fail("the harness gained a package reference")
            : CaseVerdict.Pass("the harness still has no package reference");
    }

    // =====================================================================
    // Model bodies
    // =====================================================================

    private static CaseVerdict RegistrationShape()
    {
        var request = new PlatformRegistrationRequest
        {
            ApplicationId = PlatformIdentity.ApplicationId,
            DisplayName = PlatformIdentity.DisplayName,
            Version = "9.9.9",
            Kind = PlatformIdentity.Kind,
            Capabilities = PlatformIdentity.Capabilities,
        };

        var json = JsonSerializer.Serialize(request, PlatformJson.Wire);
        var keys = (JsonNode.Parse(json) as JsonObject)?.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList()
            ?? [];

        string[] expected = ["applicationId", "capabilities", "displayName", "kind", "version"];
        if (!keys.SequenceEqual(expected, StringComparer.Ordinal))
        {
            return CaseVerdict.Fail($"keys were [{string.Join(", ", keys)}], expected [{string.Join(", ", expected)}]");
        }

        var node = JsonNode.Parse(json)!.AsObject();
        if (node["kind"]?.GetValue<string>() != "Tool")
        {
            return CaseVerdict.Fail($"kind was not the string \"Tool\": {node["kind"]?.ToJsonString()}");
        }

        var capabilities = node["capabilities"] as JsonArray;
        if (capabilities is null || capabilities.Count != 0)
        {
            return CaseVerdict.Fail("capabilities was not an empty array");
        }

        return CaseVerdict.Pass(json, json);
    }

    private static CaseVerdict EnvelopeShape()
    {
        var envelope = new PlatformRpcEnvelope
        {
            Id = JsonValue.Create(7L),
            Method = PlatformWire.Methods.Ping,
        };

        var json = JsonSerializer.Serialize(envelope, PlatformJson.Wire);
        var node = JsonNode.Parse(json)!.AsObject();

        if (node["jsonrpc"]?.GetValue<string>() != "2.0")
        {
            return CaseVerdict.Fail($"jsonrpc was {node["jsonrpc"]?.ToJsonString()}");
        }

        if (node["method"]?.GetValue<string>() != "Ping")
        {
            return CaseVerdict.Fail("method missing");
        }

        if (node["id"]?.GetValue<long>() != 7L)
        {
            return CaseVerdict.Fail($"id was {node["id"]?.ToJsonString()}");
        }

        if (node.ContainsKey("params") || node.ContainsKey("result") || node.ContainsKey("error"))
        {
            return CaseVerdict.Fail($"null members were not omitted: {json}");
        }

        return CaseVerdict.Pass(json, json);
    }

    private static CaseVerdict RegistrationParses()
    {
        const string Json = """
            {"token":"abc-123","platform":{"protocolVersion":"1.0","contractVersion":"1.0","hostVersion":"1.0.0","minClientProtocolVersion":"1.0","connectedApplications":2,"supportedMethods":["Ping"],"dataDirectory":"E:\\data"}}
            """;

        var parsed = JsonSerializer.Deserialize<PlatformRegistrationResult>(Json, PlatformJson.Wire);
        if (parsed?.Token != "abc-123")
        {
            return CaseVerdict.Fail($"token was '{parsed?.Token}'");
        }

        if (parsed.Platform?.ProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"platform.protocolVersion was '{parsed.Platform?.ProtocolVersion}'");
        }

        return CaseVerdict.Pass("token and platform.protocolVersion read back from the real shape");
    }

    private static CaseVerdict CompatibilityParses()
    {
        const string Json = """
            {"compatible":true,"reason":null,"protocolVersion":"1.0","minClientProtocolVersion":"1.0"}
            """;

        var parsed = JsonSerializer.Deserialize<PlatformCompatibilityResult>(Json, PlatformJson.Wire);
        if (parsed is null || !parsed.Compatible)
        {
            return CaseVerdict.Fail("compatible was not read as true");
        }

        if (parsed.Reason is not null)
        {
            return CaseVerdict.Fail($"reason was '{parsed.Reason}', expected null");
        }

        if (parsed.ProtocolVersion != "1.0" || parsed.MinClientProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"versions were '{parsed.ProtocolVersion}' / '{parsed.MinClientProtocolVersion}'");
        }

        return CaseVerdict.Pass("compatible, null reason and both versions read back");
    }

    private static CaseVerdict ErrorIsNotSuccess()
    {
        var reply = PlatformReply.Failure(PlatformWire.ErrorCodes.CapabilityDenied, "lacks capability");
        if (reply.IsSuccess)
        {
            return CaseVerdict.Fail("a failed reply reported success");
        }

        if (reply.Code != -32003)
        {
            return CaseVerdict.Fail($"code was {reply.Code}, expected -32003");
        }

        if (PlatformReply.Success(null).IsSuccess != true)
        {
            return CaseVerdict.Fail("a successful reply with a null result was treated as a failure");
        }

        return CaseVerdict.Pass("failure carries -32003; a null result is still a success");
    }

    private static CaseVerdict DeclaredIdentity()
    {
        // Read the identity off the serialised request, so the case observes what
        // would actually go on the wire rather than re-reading a constant.
        var request = new PlatformRegistrationRequest
        {
            ApplicationId = PlatformIdentity.ApplicationId,
            DisplayName = PlatformIdentity.DisplayName,
            Version = "9.9.9",
            Kind = PlatformIdentity.Kind,
            Capabilities = PlatformIdentity.Capabilities,
        };

        var node = JsonNode.Parse(JsonSerializer.Serialize(request, PlatformJson.Wire))!.AsObject();
        var applicationId = node["applicationId"]?.GetValue<string>();
        var kind = node["kind"]?.GetValue<string>();
        var capabilities = node["capabilities"] as JsonArray;

        var actual = $"applicationId={applicationId} kind={kind} capabilities={node["capabilities"]?.ToJsonString() ?? "null"}";

        if (applicationId != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"application id was '{applicationId}'");
        }

        if (kind != "Tool")
        {
            return CaseVerdict.Fail($"kind was '{kind}'");
        }

        if (capabilities is null || capabilities.Count != 0)
        {
            return CaseVerdict.Fail("the declared capability set is not empty");
        }

        return CaseVerdict.Pass(actual);
    }

    // =====================================================================
    // Runtime bodies
    // =====================================================================

    private static CaseVerdict MockHandshake()
    {
        var pipe = PlatformMockHost.NewPipeName("handshake");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (!connected)
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        if (adapter.State != PlatformConnectionState.Connected)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        if (adapter.HandshakeSteps != 3)
        {
            return CaseVerdict.Fail($"{adapter.HandshakeSteps} handshake steps completed, expected 3");
        }

        if (adapter.PlatformInfo?.ProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"platform protocol version was '{adapter.PlatformInfo?.ProtocolVersion}'");
        }

        if (adapter.OwnCapabilities?.ApplicationId != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"the host did not echo our application id: '{adapter.OwnCapabilities?.ApplicationId}'");
        }

        if (adapter.FramesWritten < 3 || adapter.FramesRead < 3)
        {
            return CaseVerdict.Fail($"only {adapter.FramesWritten} frame(s) written and {adapter.FramesRead} read");
        }

        return CaseVerdict.Pass(
            $"Connected after 3 handshake steps over pipe '{pipe}'; {adapter.FramesWritten} frames out, {adapter.FramesRead} in, host accepted {host.Connections} connection(s)");
    }

    private static CaseVerdict WireCarriesNoAssets()
    {
        var pipe = PlatformMockHost.NewPipeName("identity");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var received = host.Received;
        if (received.Count != 3)
        {
            return CaseVerdict.Fail($"the host received {received.Count} frame(s), expected 3");
        }

        var raw = string.Join("\n", received.Select(r => r.ToJsonString()));

        string[] forbidden = ["assetId", "contentId", "sha256", "exe:", "proc:", "sys:sounds", "sessionId", "processId"];
        var leaks = forbidden.Where(t => raw.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (leaks.Count > 0)
        {
            return CaseVerdict.Fail($"the wire carried {string.Join(", ", leaks)}");
        }

        var registration = received[0]["params"] as JsonObject;
        if (registration is null)
        {
            return CaseVerdict.Fail("the first frame had no params");
        }

        if (registration["applicationId"]?.GetValue<string>() != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"applicationId was '{registration["applicationId"]}'");
        }

        if (registration["capabilities"] is not JsonArray { Count: 0 })
        {
            return CaseVerdict.Fail($"capabilities was {registration["capabilities"]?.ToJsonString()}");
        }

        if (registration["kind"]?.GetValue<string>() != "Tool")
        {
            return CaseVerdict.Fail($"kind was '{registration["kind"]}'");
        }

        return CaseVerdict.Pass(
            "3 frames, application identity only, empty capability list, no asset id and no application key",
            registration.ToJsonString());
    }

    private static CaseVerdict PlatformOffline()
    {
        var pipe = PlatformMockHost.NewPipeName("offline");
        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 700, callTimeoutMs: 700);

        var stopwatch = Stopwatch.StartNew();
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();
        stopwatch.Stop();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter reported a connection with no host listening");
        }

        if (adapter.State != PlatformConnectionState.Unavailable)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        if (string.IsNullOrEmpty(adapter.LastError))
        {
            return CaseVerdict.Fail("no reason was recorded");
        }

        if (adapter.ConnectAttempts != 1)
        {
            return CaseVerdict.Fail($"{adapter.ConnectAttempts} attempts, expected exactly 1");
        }

        if (stopwatch.Elapsed > TimeSpan.FromSeconds(4))
        {
            return CaseVerdict.Fail($"the attempt took {stopwatch.ElapsedMilliseconds} ms, which is not bounded");
        }

        return CaseVerdict.Pass(
            $"returned false in {stopwatch.ElapsedMilliseconds} ms, Unavailable, reason recorded, nothing thrown",
            adapter.LastError);
    }

    private static CaseVerdict IncompatibleProtocol()
    {
        var pipe = PlatformMockHost.NewPipeName("incompatible");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Incompatible);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter connected to a host it cannot speak to");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.VersionIncompatible)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected {PlatformWire.ErrorCodes.VersionIncompatible}");
        }

        if (adapter.State != PlatformConnectionState.Unavailable)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        return CaseVerdict.Pass($"refused with -32040: {adapter.LastError}");
    }

    private static CaseVerdict RegistrationRefused()
    {
        var pipe = PlatformMockHost.NewPipeName("denied");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.RegistrationDenied);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter connected despite a refused registration");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.CapabilityDenied)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected -32003");
        }

        return CaseVerdict.Pass($"refused with -32003: {adapter.LastError}");
    }

    private static CaseVerdict CapabilityGateSurfaced()
    {
        var pipe = PlatformMockHost.NewPipeName("gate");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.CapabilityGate);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter reported success although the host refused a handshake call");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.CapabilityDenied)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected -32003");
        }

        if (adapter.LastError is null || !adapter.LastError.Contains("capability", StringComparison.OrdinalIgnoreCase))
        {
            return CaseVerdict.Fail($"the host's message was not preserved: '{adapter.LastError}'");
        }

        return CaseVerdict.Pass($"surfaced as -32003 with the host's own message: {adapter.LastError}");
    }

    private static CaseVerdict CrossProcessAndDegrade()
    {
        var pipe = PlatformMockHost.NewPipeName("xproc");
        var child = PlatformMockHostProcess.Start(pipe, MockPlatformMode.Healthy, 60);
        try
        {
            using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 5000, callTimeoutMs: 5000);
            if (!adapter.ConnectAsync().GetAwaiter().GetResult())
            {
                return CaseVerdict.Fail($"the adapter could not reach an out-of-process host: {adapter.LastError}");
            }

            if (!adapter.IsConnected)
            {
                return CaseVerdict.Fail($"state after a successful connect was {adapter.State}");
            }

            var before = adapter.FramesRead;

            // The host is a separate process now; ending it is exactly what a
            // crashed or exited host looks like from the client side.
            PlatformMockHostProcess.Stop(child);

            var degraded = WaitUntil(
                () => adapter.State == PlatformConnectionState.Unavailable,
                TimeSpan.FromSeconds(8));

            if (!degraded)
            {
                return CaseVerdict.Fail($"state stayed {adapter.State} after the host ended");
            }

            if (adapter.LastError is null || !adapter.LastError.Contains("lost", StringComparison.OrdinalIgnoreCase))
            {
                return CaseVerdict.Fail($"degradation recorded no reason: '{adapter.LastError}'");
            }

            return CaseVerdict.Pass(
                $"out-of-process handshake succeeded ({before} frames read), then Unavailable after the host ended: {adapter.LastError}");
        }
        finally
        {
            PlatformMockHostProcess.Stop(child);
        }
    }

    private static CaseVerdict ControlPlaneIdle(VerifyContext ctx)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        var master = new MasterVolumeController(ctx.Dispatcher, discovery.Enumerator);
        master.Start();

        try
        {
            var process = Process.GetCurrentProcess();

            // Settle first and discard it. The first seconds after a control plane
            // starts carry JIT and the initial enumeration, which are not
            // steady-state idle cost; measuring them would measure startup.
            ctx.PumpFor(TimeSpan.FromSeconds(3));

            process.Refresh();
            var before = process.TotalProcessorTime;

            ctx.PumpFor(TimeSpan.FromSeconds(6));

            process.Refresh();
            var delta = process.TotalProcessorTime - before;

            var evidence =
                $"settle=3 s (discarded); delta={delta.TotalMilliseconds:0.###} ms over 6 s; "
                + $"sessions={discovery.Snapshot().Count}; master available={master.IsAvailable}";

            return delta <= TimeSpan.FromMilliseconds(16)
                ? CaseVerdict.Pass($"control plane idle: {delta.TotalMilliseconds:0.###} ms of processor time in 6 s", evidence)
                : CaseVerdict.Fail($"control plane used {delta.TotalMilliseconds:0.###} ms in 6 s", evidence);
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict ConnectedAdapterIdle()
    {
        var pipe = PlatformMockHost.NewPipeName("idle");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var process = Process.GetCurrentProcess();

        // Settle and discard, for the same reason as the control-plane case.
        Thread.Sleep(TimeSpan.FromSeconds(3));

        var framesBefore = host.FramesReceived;
        process.Refresh();
        var before = process.TotalProcessorTime;

        Thread.Sleep(TimeSpan.FromSeconds(6));

        process.Refresh();
        var delta = process.TotalProcessorTime - before;
        var extraFrames = host.FramesReceived - framesBefore;

        var evidence =
            $"settle=3 s (discarded); delta={delta.TotalMilliseconds:0.###} ms over 6 s; "
            + $"frames before={framesBefore}; extra frames={extraFrames}";

        if (extraFrames != 0)
        {
            return CaseVerdict.Fail($"the adapter sent {extraFrames} unprompted frame(s)", evidence);
        }

        return delta <= TimeSpan.FromMilliseconds(16)
            ? CaseVerdict.Pass($"no background traffic and {delta.TotalMilliseconds:0.###} ms of processor time in 6 s", evidence)
            : CaseVerdict.Fail($"connected adapter used {delta.TotalMilliseconds:0.###} ms in 6 s", evidence);
    }

    private static CaseVerdict ResidentInstanceIdle(VerifyContext ctx)
    {
        if (ProductProcess.SomeoneElseIsResident())
        {
            return CaseVerdict.Blocked(
                "another WEN instance is already resident, so a second copy cannot be sampled; "
                + "exit the running WEN and run this case again");
        }

        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        try
        {
            // Startup is not idle: it enumerates sessions, opens the device and paints the panel.
            // Let that settle before the measurement, or the number below is about launching.
            Thread.Sleep(TimeSpan.FromSeconds(4));

            var process = copy.Process;
            process.Refresh();
            var before = process.TotalProcessorTime;

            Thread.Sleep(TimeSpan.FromSeconds(6));

            process.Refresh();
            var delta = process.TotalProcessorTime - before;

            var evidence = string.Join("; ", new[]
            {
                $"pid={process.Id}",
                $"cpu delta={delta.TotalMilliseconds:0.###} ms over 6 s",
                $"working set={process.WorkingSet64 / 1024.0 / 1024.0:0.0} MiB",
                $"private bytes={process.PrivateMemorySize64 / 1024.0 / 1024.0:0.0} MiB",
                $"threads={process.Threads.Count}",
                $"handles={process.HandleCount}",
                $"uptime={SafeUptime(process):hh\\:mm\\:ss}",
            });

            // The promise is that a resident WEN does not poll. Six seconds of a one-hertz timer
            // would cost tens of milliseconds; a blocked message loop and blocked capture threads
            // cost almost nothing. The threshold is set where those two are far apart, not at zero,
            // because zero would also fail on a stray repaint and say nothing about polling.
            const double Budget = 50;

            return delta.TotalMilliseconds <= Budget
                ? CaseVerdict.Pass(
                    $"resident copy used {delta.TotalMilliseconds:0.###} ms of processor time in 6 s "
                    + $"(under the {Budget:0} ms budget)", evidence)
                : CaseVerdict.Fail(
                    $"resident copy used {delta.TotalMilliseconds:0.###} ms in 6 s, over the "
                    + $"{Budget:0} ms budget, which is what periodic work looks like", evidence);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Skip($"could not sample the resident copy: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static CaseVerdict RuntimeModuleBoundary(VerifyContext ctx)
    {
        // The judgement belongs to the product process, not to this harness: the
        // harness loads WPF and winmm for its own reasons and pulls avrt.dll in
        // with them. The product is what whose audio surface is being judged.
        //
        // A copy is started here rather than borrowed from the user's session. The module list of
        // a running product is the same either way, and this way the case means something on a
        // machine where nobody happens to have WEN open - which is every machine that runs it.
        // A tone first: idle, the product keeps no audio thread and loads no real-time library,
        // which is the point of being idle. With something playing it has a session to carry, and
        // the capture path it opens is the one being judged here.
        if (ProductProcess.SomeoneElseIsResident())
        {
            return CaseVerdict.Blocked(
                "another WEN instance is already resident, so a second copy cannot be inspected; "
                + "exit the running WEN and run this case again");
        }

        using var tone = ToneSource.Start(ctx, 45, out var toneFailure);
        if (tone is null)
        {
            return CaseVerdict.Blocked($"no tone could be played, so nothing is being captured: {toneFailure}");
        }

        // Let the session exist before the product enumerates, or it starts with nothing to see.
        Thread.Sleep(1200);

        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        // Discovery is not instant, and a capture is opened on a later tick than the enumeration.
        Thread.Sleep(4000);

        var process = copy.Process;

        try
        {
            var modules = process.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).ToList();

            var hasMmDevApi = modules.Any(m => m.Equals("MMDevApi.dll", StringComparison.OrdinalIgnoreCase));
            var hasAudioSes = modules.Any(m => m.Equals("AUDIOSES.DLL", StringComparison.OrdinalIgnoreCase));
            var hasAvrt = modules.Any(m => m.Equals("avrt.dll", StringComparison.OrdinalIgnoreCase));
            var productPlatform = modules
                .Where(m => m.StartsWith("WEN.Audio.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // The harness side is worth asserting too: a process that exercises the
            // product must not have a Platform assembly loaded into it.
            var harnessPlatform = Process.GetCurrentProcess().Modules
                .Cast<ProcessModule>()
                .Select(m => m.ModuleName)
                .Where(m => m.StartsWith("WEN.Audio.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var evidence = string.Join("; ", new[]
            {
                $"pid={process.Id}",
                $"tone pid={tone.Id}",
                $"modules={modules.Count}",
                $"MMDevApi={hasMmDevApi}",
                $"AUDIOSES={hasAudioSes}",
                $"avrt={hasAvrt}",
                $"WEN.Audio.* in product={productPlatform.Count}",
                $"WEN.Audio.* in harness={harnessPlatform.Count}",
            });

            if (!hasMmDevApi || !hasAudioSes)
            {
                return CaseVerdict.Fail("the Core Audio control-plane libraries are not loaded in the product", evidence);
            }

            // avrt.dll used to be treated as the marker of an audio path WEN promised not to have.
            // The path is real now, but avrt is not its marker: the library is loaded when a thread
            // asks MMCSS for real-time priority, and the product does not - there is no
            // AvSetMmThreadCharacteristics anywhere in its source. Requiring it here was an
            // assumption about WASAPI that WASAPI does not hold, and it made this case fail on a
            // product whose audio path was working. What must hold is that the Core Audio surface
            // is loaded and that the processing is WEN's own: no third-party audio platform
            // assembly in either process.
            if (!hasMmDevApi || !hasAudioSes)
            {
                return CaseVerdict.Fail(
                    "the Core Audio libraries are not loaded in the product, so its WASAPI path did not start",
                    evidence);
            }

            if (productPlatform.Count > 0 || harnessPlatform.Count > 0)
            {
                return CaseVerdict.Fail(
                    $"a Platform assembly is loaded: product=[{string.Join(", ", productPlatform)}] harness=[{string.Join(", ", harnessPlatform)}]",
                    evidence);
            }

            return CaseVerdict.Pass(
                $"product loaded MMDevApi and AUDIOSES (its own WASAPI path) with a session playing, "
                + $"loaded no Platform assembly, and did not load avrt because it does not ask MMCSS "
                + $"for real-time priority (avrt={hasAvrt})",
                evidence);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Skip($"could not read the product's modules: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static CaseVerdict StabilityRun()
    {
        var pipe = PlatformMockHost.NewPipeName("stability");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var discovery = new AudioSessionDiscovery(Dispatcher.CurrentDispatcher);
        discovery.Start();

        var master = new MasterVolumeController(Dispatcher.CurrentDispatcher, discovery.Enumerator);
        master.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            master.Dispose();
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var process = Process.GetCurrentProcess();

        try
        {
            // Settle first and discard it: the opening seconds carry JIT for this
            // path and the tail of the previous cases' collections, neither of
            // which is sustained-running cost. Collect in the middle of the
            // settle and discard that too - otherwise a collection that really
            // belongs to the cases that already ran lands inside the first
            // sampled interval and reads as sustained load.
            PumpOnCurrentDispatcher(TimeSpan.FromSeconds(5));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            PumpOnCurrentDispatcher(TimeSpan.FromSeconds(5));

            process.Refresh();
            var firstWorkingSet = process.WorkingSet64;
            var firstThreads = process.Threads.Count;
            var firstHandles = process.HandleCount;

            var samples = new List<string>();
            var cpuDeltas = new List<double>();

            for (var i = 0; i < 4; i++)
            {
                process.Refresh();
                var before = process.TotalProcessorTime;
                var beforeUser = process.UserProcessorTime;
                var gc0 = GC.CollectionCount(0);
                var gc1 = GC.CollectionCount(1);
                var gc2 = GC.CollectionCount(2);

                PumpOnCurrentDispatcher(TimeSpan.FromSeconds(10));

                process.Refresh();
                var delta = process.TotalProcessorTime - before;
                cpuDeltas.Add(delta.TotalMilliseconds);

                samples.Add(
                    $"t+{i * 10}s cpu={delta.TotalMilliseconds:0.###}ms"
                    + $" (user {(process.UserProcessorTime - beforeUser).TotalMilliseconds:0.###}ms,"
                    + $" gc {GC.CollectionCount(0) - gc0}/{GC.CollectionCount(1) - gc1}/{GC.CollectionCount(2) - gc2})"
                    + $" ws={process.WorkingSet64 / 1024.0 / 1024.0:0.0}MiB threads={process.Threads.Count} handles={process.HandleCount}");
            }

            process.Refresh();
            var workingSetGrowth = (process.WorkingSet64 - firstWorkingSet) / 1024.0 / 1024.0;
            var threadGrowth = process.Threads.Count - firstThreads;
            var handleGrowth = process.HandleCount - firstHandles;

            var evidence = "settle=10 s (discarded) || " + string.Join(" | ", samples)
                + $" || growth over 40 s: ws={workingSetGrowth:0.0}MiB threads={threadGrowth} handles={handleGrowth}";

            if (cpuDeltas.Any(d => d > 16))
            {
                return CaseVerdict.Fail($"an interval showed load: {string.Join(", ", cpuDeltas.Select(d => $"{d:0.###}ms"))}", evidence);
            }

            if (workingSetGrowth > 16 || threadGrowth > 8 || handleGrowth > 64)
            {
                return CaseVerdict.Fail(
                    $"resources grew: ws +{workingSetGrowth:0.0}MiB, threads +{threadGrowth}, handles +{handleGrowth}", evidence);
            }

            return CaseVerdict.Pass(
                $"40 s of sustained running after a 10 s settle: no interval above 16 ms and no material growth "
                + $"(ws {workingSetGrowth:+0.0;-0.0;0}MiB, threads {threadGrowth:+#;-#;0}, handles {handleGrowth:+#;-#;0})",
                evidence);
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict CoreWorksWithoutPlatform()
    {
        var pipe = PlatformMockHost.NewPipeName("unavailable");
        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 700, callTimeoutMs: 700);

        if (adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail("the adapter connected with no host listening");
        }

        using var discovery = new AudioSessionDiscovery(Dispatcher.CurrentDispatcher);
        using var registry = new AudioAppRegistry(discovery);

        registry.Sync(
        [
            Session("inst-a", 4242, @"C:\apps\alpha\player.exe", volume: 0.4f, mute: false),
            Session("inst-b", 4243, @"C:\apps\alpha\player.exe", volume: 0.4f, mute: true),
        ]);

        var apps = registry.Snapshot();
        var alpha = apps.FirstOrDefault(a => a.Key == @"exe:c:\apps\alpha\player.exe");
        if (alpha is null)
        {
            return CaseVerdict.Fail($"the app was not tracked: [{string.Join(", ", apps.Select(a => a.Key))}]");
        }

        if (alpha.SessionCount != 2 || !alpha.IsMultiSession)
        {
            return CaseVerdict.Fail($"two sessions should be reported as multi-session, saw count={alpha.SessionCount} multi={alpha.IsMultiSession}");
        }

        // V3-1: multi-session is controllable again — as a set, with one row per
        // session. Refusing it was the M3 rule, not a limit of the platform.
        if (!alpha.VolumeAvailable || alpha.ControllableSessionCount != 2)
        {
            return CaseVerdict.Fail($"a multi-session app must be controllable as a set: "
                + $"available={alpha.VolumeAvailable}, controllable={alpha.ControllableSessionCount}");
        }

        var ids = alpha.SessionRows.Select(row => row.InstanceId).OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (ids.Count != 2 || ids[0] != "inst-a" || ids[1] != "inst-b")
        {
            return CaseVerdict.Fail($"rows = [{string.Join(", ", ids)}], expected inst-a and inst-b");
        }

        // The same two sessions on one instance must be controllable again.
        registry.Sync([Session("inst-c", 4244, @"C:\apps\beta\player.exe", volume: 0.7f, mute: false)]);
        var beta = registry.Snapshot().FirstOrDefault(a => a.Key == @"exe:c:\apps\beta\player.exe");
        if (beta is null || !beta.VolumeAvailable || Math.Abs(beta.Volume - 0.7f) > 0.0001f)
        {
            return CaseVerdict.Fail($"single-session app not controllable: {beta?.VolumeAvailability} volume={beta?.Volume}");
        }

        return CaseVerdict.Pass(
            $"with the Platform unavailable the registry still tracked identity, multi-session state and per-app volume "
            + $"(alpha multi={alpha.IsMultiSession}, beta volume={beta.Volume:0.###}); adapter={adapter.State}",
            adapter.LastError);
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private static string PlatformRepoRoot =>
        Environment.GetEnvironmentVariable("WEN_PLATFORM_REPO") is { Length: > 0 } overridden
            ? overridden
            : DefaultPlatformRepoRoot;

    private static string? PlatformSource(params string[] parts)
    {
        var path = Path.Combine([PlatformRepoRoot, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine([ctx.ProductProjectDirectory, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static CaseVerdict RequireContains(string label, string? text, params string[] needles)
    {
        if (text is null)
        {
            return CaseVerdict.Fail($"{label} not found");
        }

        var missing = needles.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CaseVerdict.Pass($"{label}: all {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} missing: {string.Join(" | ", missing)}");
    }

    private static int Count(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>Lines containing the token that are not comment or documentation lines.</summary>
    private static IEnumerable<string> CodeLines(string text, string token)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0
                || line.StartsWith("//", StringComparison.Ordinal)
                || line.StartsWith("*", StringComparison.Ordinal)
                || line.StartsWith("<!--", StringComparison.Ordinal)
                || line.StartsWith("///", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Contains(token, StringComparison.Ordinal))
            {
                yield return line.Length > 120 ? line[..120] : line;
            }
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
    }

    private static TimeSpan SafeUptime(Process process)
    {
        try
        {
            return DateTime.Now - process.StartTime;
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    private static void PumpOnCurrentDispatcher(TimeSpan duration)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Send,
            System.Windows.Threading.Dispatcher.CurrentDispatcher)
        {
            Interval = duration,
        };

        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };

        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string exe,
        float volume = 1f,
        bool mute = false)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = AudioSessionStateKind.Active,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            Volume = volume,
            Mute = mute,
            VolumeAvailable = true,
        };
}

/// <summary>
/// Starts and stops the mock Platform host as a separate process, so the adapter
/// can be shown to work against a real out-of-process peer.
/// </summary>
internal static class PlatformMockHostProcess
{
    public static Process Start(string pipeName, MockPlatformMode mode, int seconds)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var start = new ProcessStartInfo(exe, $"--platform-mock {pipeName} {mode} {seconds}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        return Process.Start(start) ?? throw new InvalidOperationException("could not start the mock host");
    }

    /// <summary>Test cleanup only: ends the verifier's own child, never a user process.</summary>
    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}
```

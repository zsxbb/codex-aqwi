using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexClient;

public partial class MainWindow : Window
{
    private string _gameRoot;
    private string _managedDir;
    private Process _gameProcess;
    private IntPtr _gameJob = IntPtr.Zero;
    private IntPtr _gameHwnd = IntPtr.Zero;
    private PipeClient _pipe;
    private string _pipeName;
    private UpdateInfo _availableUpdate;
    private bool _updatingUi;
    private volatile bool _gameReady;
    private System.Windows.Controls.Button _activeMenuBtn;
    private readonly Dictionary<string, string> _state = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Threading.DispatcherTimer _resizeTimer;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Codex Infinity v{AutoUpdater.CurrentVersion}";
        _resizeTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            ResizeGameWindow();
        };
        GamePanel.Resize += (_, _) =>
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        GamePanel.MouseDown += (_, _) => FocusGame();
        GamePanel.GotFocus += (_, _) => FocusGame();
        Activated += (_, _) => FocusGame();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PreviewKeyUp += MainWindow_PreviewKeyUp;
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (MenuPopup.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                MenuPopup.IsOpen = false;
                e.Handled = true;
            }
            return;
        }
        if (_gameHwnd == IntPtr.Zero || !Win32Interop.IsWindow(_gameHwnd)) return;

        // If WPF received Enter/Space/Escape/Tab/Backspace instead of Unity, forward it directly
        int vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        if (vk != 0 && (e.Key == Key.Enter || e.Key == Key.Return || e.Key == Key.Escape ||
                        e.Key == Key.Tab || e.Key == Key.Space || e.Key == Key.Back))
        {
            Win32Interop.FocusChildWindow(_gameHwnd);
            Win32Interop.ForwardKeyToWindow(_gameHwnd, vk, false);
            e.Handled = true;
        }
    }

    private void MainWindow_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (MenuPopup.IsOpen) return;
        if (_gameHwnd == IntPtr.Zero || !Win32Interop.IsWindow(_gameHwnd)) return;

        int vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        if (vk != 0 && (e.Key == Key.Enter || e.Key == Key.Return || e.Key == Key.Escape ||
                        e.Key == Key.Tab || e.Key == Key.Space || e.Key == Key.Back))
        {
            Win32Interop.ForwardKeyToWindow(_gameHwnd, vk, true);
            e.Handled = true;
        }
    }

    private void FocusGame()
    {
        if (!_gameReady || MenuPopup.IsOpen || OverlayPanel.Visibility == Visibility.Visible) return;
        IntPtr hwnd = _gameHwnd;
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return;
        // Check responsiveness off-thread first so clicking during startup/loading never freezes WPF
        Task.Run(() =>
        {
            if (!Win32Interop.IsWindowResponsive(hwnd, 80)) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_gameReady && !MenuPopup.IsOpen && _gameHwnd == hwnd)
                    Win32Interop.FocusChildWindow(hwnd);
            }, System.Windows.Threading.DispatcherPriority.Background);
        });
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _ = CheckUpdatesSilentlyAsync();
        await PrepareAndLaunchAsync();
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        try
        {
            var info = await AutoUpdater.CheckForUpdateAsync();
            if (info != null)
            {
                _availableUpdate = info;
                Dispatcher.Invoke(() =>
                {
                    BtnUpdate.Content = $"Update v{info.LatestVersion}";
                    BtnUpdate.ToolTip = $"New version {info.TagName} available. Click to install.";
                    BtnUpdate.Visibility = Visibility.Visible;
                });
            }
        }
        catch { }
    }

    private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate == null) return;
        await PromptAndApplyUpdateAsync(_availableUpdate);
    }

    private async Task PromptAndApplyUpdateAsync(UpdateInfo info)
    {
        var result = System.Windows.MessageBox.Show(
            $"Codex Infinity {info.TagName} is available (you are on v{AutoUpdater.CurrentVersion}).\n\nDownload and restart now?",
            "Update Available",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (result != MessageBoxResult.Yes) return;

        try
        {
            BtnUpdate.IsEnabled = false;
            BtnUpdate.Content = "Downloading...";
            await AutoUpdater.DownloadAndApplyUpdateAsync(info);
            Close();
        }
        catch (Exception ex)
        {
            BtnUpdate.IsEnabled = true;
            BtnUpdate.Content = $"Update v{info.LatestVersion}";
            System.Windows.MessageBox.Show("Update failed:\n" + ex.Message, "Codex Infinity");
        }
    }

    private async Task PrepareAndLaunchAsync()
    {
        BtnLaunch.Visibility = Visibility.Collapsed;
        BtnSelectFolder.Visibility = Visibility.Collapsed;
        LoadingBar.Visibility = Visibility.Visible;
        _gameReady = false;
        GameHost.Visibility = Visibility.Visible;
        OverlayPanel.Visibility = Visibility.Visible;

        SetStatus("Locating game...", "#FFD60A");
        OverlayStatus.Text = "Searching for AdventureQuest Worlds: Infinity installation...";

        _gameRoot = GameLocator.FindGameRoot();
        if (string.IsNullOrEmpty(_gameRoot))
        {
            SetStatus("Game not found", "#FF453A");
            OverlayStatus.Text = "Could not locate AdventureQuest Worlds: Infinity automatically.\nPlease select the folder containing AdventureQuest Worlds Infinity.exe.";
            BtnSelectFolder.Visibility = Visibility.Visible;
            return;
        }

        _managedDir = GameLocator.GetManagedDir(_gameRoot);
        SetStatus("Patching...", "#FFD60A");
        OverlayStatus.Text = "Deploying Codex DLLs and verifying Assembly-CSharp.dll...";

        try
        {
            string result = await Task.Run(() => GamePatcher.EnsurePatched(_managedDir));
            OverlayStatus.Text = $"{result}\nLaunching AQW Infinity...";
        }
        catch (Exception ex)
        {
            SetStatus("Patch error", "#FF453A");
            OverlayStatus.Text = "Failed to patch game:\n" + ex.Message + "\n\nMake sure the game is closed before launching.";
            LoadingBar.Visibility = Visibility.Collapsed;
            BtnLaunch.Visibility = Visibility.Visible;
            BtnSelectFolder.Visibility = Visibility.Visible;
            return;
        }

        await LaunchAndEmbedGameAsync();
    }

    private async Task LaunchAndEmbedGameAsync()
    {
        _pipe?.Dispose();
        _pipeName = "codex-" + Guid.NewGuid().ToString("N");
        _pipe = new PipeClient(_pipeName);
        _pipe.ConnectionChanged += OnPipeConnectionChanged;
        _pipe.StateReceived += OnPipeStateReceived;
        _pipe.Start();

        GameHost.Visibility = Visibility.Visible;
        UpdateLayout();
        IntPtr panelHandle = GamePanel.Handle;
        int initW = Math.Max(800, GamePanel.ClientSize.Width);
        int initH = Math.Max(480, GamePanel.ClientSize.Height);

        string exePath = GameLocator.GetExePath(_gameRoot);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = _gameRoot,
            Arguments = $"-parentHWND {panelHandle.ToInt64()} -screen-fullscreen 0 -screen-width {initW} -screen-height {initH} -popupwindow",
            UseShellExecute = false
        };
        psi.Environment["CODEX_PIPE"] = _pipeName;
        psi.Environment["SteamAppId"] = "1979810";

        try
        {
            _gameProcess = Process.Start(psi);
            if (_gameProcess != null)
            {
                if (_gameJob == IntPtr.Zero)
                    _gameJob = Win32Interop.CreateKillOnCloseJob();
                Win32Interop.AssignToJob(_gameJob, _gameProcess.Handle);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Launch failed", "#FF453A");
            OverlayStatus.Text = "Failed to launch game:\n" + ex.Message;
            BtnLaunch.Visibility = Visibility.Visible;
            return;
        }

        if (_gameProcess == null)
        {
            SetStatus("Launch failed", "#FF453A");
            OverlayStatus.Text = "Game process did not start.";
            BtnLaunch.Visibility = Visibility.Visible;
            return;
        }

        _gameProcess.EnableRaisingEvents = true;
        _gameProcess.Exited += (_, _) => Dispatcher.Invoke(() =>
        {
            _gameHwnd = IntPtr.Zero;
            _gameReady = false;
            OverlayPanel.Visibility = Visibility.Visible;
            LoadingBar.Visibility = Visibility.Collapsed;
            OverlayStatus.Text = "Game closed.";
            LoadingBar.Visibility = Visibility.Collapsed;
            BtnLaunch.Visibility = Visibility.Visible;
            BtnSelectFolder.Visibility = Visibility.Visible;
            SetStatus("Game closed", "#AEAEB2");
        });

        SetStatus("Starting Unity...", "#FFD60A");
        OverlayStatus.Text = "Starting AdventureQuest Worlds: Infinity...";

        var proc = _gameProcess;
        IntPtr childHwnd = await Task.Run(async () =>
        {
            for (int i = 0; i < 150; i++)
            {
                if (proc.HasExited) return IntPtr.Zero;
                IntPtr child = Win32Interop.GetWindow(panelHandle, Win32Interop.GW_CHILD);
                if (child != IntPtr.Zero) return child;
                await Task.Delay(200);
            }
            return IntPtr.Zero;
        });

        if (childHwnd != IntPtr.Zero)
        {
            _gameHwnd = childHwnd;
            ResizeGameWindow();
            OverlayPanel.Visibility = Visibility.Collapsed;
            SetStatus(_pipe?.IsConnected == true ? "Ready" : "Loading game...", _pipe?.IsConnected == true ? "#30D158" : "#FFD60A");
        }
        else if (!proc.HasExited)
        {
            OverlayPanel.Visibility = Visibility.Collapsed;
            SetStatus("Connecting...", "#FFD60A");
        }
    }

    private void ResizeGameWindow()
    {
        IntPtr hwnd = _gameHwnd;
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return;
        int w = Math.Max(1, GamePanel.ClientSize.Width);
        int h = Math.Max(1, GamePanel.ClientSize.Height);
        Task.Run(() =>
        {
            if (Win32Interop.IsWindow(hwnd))
            {
                Win32Interop.SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    0, 0, w, h,
                    Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW | Win32Interop.SWP_ASYNCWINDOWPOS);
            }
        });
    }

    private void OnPipeConnectionChanged(bool connected)
    {
        Dispatcher.Invoke(() =>
        {
            if (connected)
            {
                _gameReady = true;
                SetStatus("Ready", "#30D158");
                FocusGame();
            }
            else if (_gameProcess != null && !_gameProcess.HasExited)
                SetStatus("Connecting...", "#FFD60A");
            else
            {
                _gameReady = false;
                SetStatus("Disconnected", "#AEAEB2");
            }
        });
    }

    private void OnPipeStateReceived(Dictionary<string, string> snapshot)
    {
        Dispatcher.Invoke(() =>
        {
            foreach (var kv in snapshot)
                _state[kv.Key] = kv.Value;

            _updatingUi = true;
            // Top-right Auto Attack pill represents Auto Attack + Auto Skills + Auto Target
            ToggleAutoAtk.IsChecked = IsTrue("autoAttackSlot0");
            ToggleInfRange.IsChecked = IsTrue("infiniteRange");
            ToggleKeepCell.IsChecked = IsTrue("keepCellOnDeath");
            _updatingUi = false;

            string player = GetVal("player");
            string cell = GetVal("cell");

            if (!string.IsNullOrEmpty(player))
                SetStatus($"{player} • {cell}", "#30D158");
            else
                SetStatus("Ready", "#30D158");
        });
    }

    private bool IsTrue(string key) =>
        _state.TryGetValue(key, out string v) && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));

    private string GetVal(string key) =>
        _state.TryGetValue(key, out string v) ? v : "";

    private void SetStatus(string text, string hexColor)
    {
        StatusText.Text = text;
        StatusDot.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(hexColor)!;
    }

    private void SendSet(string key, bool value) => _pipe?.Send("set", key, value ? "1" : "0");

    private void ToggleAutoAtk_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        bool on = ToggleAutoAtk.IsChecked == true;
        // One simple pill controls Auto Attack + Auto Skills + Auto Target together
        SendSet("autoAttackSlot0", on);
        SendSet("autoSkills", on);
        if (on) SendSet("autoTarget", true);
    }

    private void ToggleInfRange_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        SendSet("infiniteRange", ToggleInfRange.IsChecked == true);
    }

    private void ToggleKeepCell_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        SendSet("keepCellOnDeath", ToggleKeepCell.IsChecked == true);
    }

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn) return;

        if (MenuPopup.IsOpen && _activeMenuBtn == btn)
        {
            MenuPopup.IsOpen = false;
            return;
        }

        if (_activeMenuBtn != null)
            _activeMenuBtn.Background = System.Windows.Media.Brushes.Transparent;

        _activeMenuBtn = btn;
        btn.Background = (SolidColorBrush)FindResource("PressedBg");

        MenuPopupContent.Children.Clear();
        BuildPopupContent(btn.Name);

        MenuPopup.PlacementTarget = btn;
        MenuPopup.IsOpen = true;
    }

    private void MenuPopup_Closed(object sender, EventArgs e)
    {
        if (_activeMenuBtn != null)
        {
            _activeMenuBtn.Background = System.Windows.Media.Brushes.Transparent;
            _activeMenuBtn = null;
        }
        FocusGame();
    }

    private void BuildPopupContent(string menuName)
    {
        switch (menuName)
        {
            case "BtnCombat":
                AddHint("Auto Attack automatically targets enemies and casts skills.");
                AddSection("TARGETING");
                AddToggleRow("Filter by Monster Name", "Only target listed monsters", "targetByName");
                AddInlineInput("Monster names (e.g. Mummy, Slime)", "targetSearchNames");
                AddActionButton("Clear Current Target", () => _pipe?.Send("action", "clearTarget"));
                AddDivider();
                AddSection("MOVEMENT");
                AddToggleRow("Auto Move to Target", "Walk toward monster when out of range", "autoMove");
                AddToggleRow("Noclip", "Walk freely through walls", "noclip");
                break;

            case "BtnMaid":
                AddHint("Automatically follow and assist another player.");
                AddSection("FOLLOW SETTINGS");
                AddToggleRow("Enable Maid", "Turn follow logic on", "maidEnabled");
                AddToggleRow("Maid Active", "Start following master now", "maidActive");
                AddDivider();
                AddSection("MASTER USERNAME");
                AddInlineInput("Exact player username", "maidTargetUsername");
                break;

            case "BtnLoot":
                AddHint("Automatically pick up drops while farming.");
                AddSection("LOOT SETTINGS");
                AddToggleRow("Auto Loot", "Enable automatic drop pickup", "autoLoot");
                AddDivider();
                AddSection("LOOT MODE");
                AddSegmentedModes(new[] { ("None", "None"), ("Selected", "SelectDrop"), ("All Drops", "AllDrop") });
                AddDivider();
                AddSection("FILTER ITEM NAMES");
                AddInlineInput("Item names (comma separated)", "lootSearchNames");
                break;

            case "BtnVoice":
                bool vOn = IsTrue("voiceOn");
                AddHint($"Status: {GetVal("voiceStatus")} • {GetVal("peers")} peer(s) in room");
                AddActionButton(vOn ? "Disconnect Voice Chat" : "Connect Voice Chat", () =>
                {
                    _pipe?.Send("voice", "toggle", vOn ? "0" : "1");
                    MenuPopup.IsOpen = false;
                }, vOn ? "#4D3335" : "#2B5942");
                AddDivider();
                AddSection("AUDIO");
                AddVoiceToggleRow("Mute Microphone", "voiceMuted", "mute");
                AddVoiceToggleRow("Deafen Audio", "voiceDeaf", "deafen");
                AddDivider();
                AddSection($"VOLUME ({GetVal("voiceVol")}x)");
                AddVolumeRow();
                break;

            case "BtnMore":
                if (_availableUpdate != null)
                {
                    AddActionButton($"Update to {_availableUpdate.TagName}", () =>
                    {
                        MenuPopup.IsOpen = false;
                        _ = PromptAndApplyUpdateAsync(_availableUpdate);
                    }, "#0A84FF");
                    AddDivider();
                }
                AddSection($"CODEX INFINITY v{AutoUpdater.CurrentVersion}");
                AddActionButton("Check for Updates", async () =>
                {
                    MenuPopup.IsOpen = false;
                    try
                    {
                        var info = await AutoUpdater.CheckForUpdateAsync();
                        if (info == null)
                        {
                            System.Windows.MessageBox.Show($"You are already on the latest version (v{AutoUpdater.CurrentVersion}).", "Codex Infinity");
                        }
                        else
                        {
                            _availableUpdate = info;
                            BtnUpdate.Content = $"Update v{info.LatestVersion}";
                            BtnUpdate.Visibility = Visibility.Visible;
                            await PromptAndApplyUpdateAsync(info);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show("Could not check for updates:\n" + ex.Message, "Codex Infinity");
                    }
                });
                AddDivider();
                AddSection("IN-GAME & ROOM");
                AddActionButton("Print Map Information in Chat", () => { _pipe?.Send("action", "mapInfo"); MenuPopup.IsOpen = false; });
                AddActionButton("List Room Cells in Chat", () => { _pipe?.Send("action", "listCells"); MenuPopup.IsOpen = false; });
                AddActionButton("Open Developer Console", () => { _pipe?.Send("action", "devConsole"); MenuPopup.IsOpen = false; });
                AddDivider();
                AddSection("MAINTENANCE");
                AddActionButton("Reset All Features", () => { _pipe?.Send("action", "resetAll"); MenuPopup.IsOpen = false; });
                AddActionButton("Open Game Folder", () =>
                {
                    if (!string.IsNullOrEmpty(_gameRoot) && Directory.Exists(_gameRoot))
                        Process.Start(new ProcessStartInfo("explorer.exe", _gameRoot) { UseShellExecute = true });
                    MenuPopup.IsOpen = false;
                });
                AddActionButton("Open Log File", () =>
                {
                    MenuPopup.IsOpen = false;
                    AppLogger.Info("Opened log file from menu.");
                    if (File.Exists(AppLogger.LogFilePath))
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{AppLogger.LogFilePath}\"") { UseShellExecute = true });
                    else
                        System.Windows.MessageBox.Show($"No log file created yet.\nPath: {AppLogger.LogFilePath}", "Codex Infinity");
                });
                AddActionButton("Re-Patch Game DLL", () =>
                {
                    MenuPopup.IsOpen = false;
                    if (_gameProcess != null && !_gameProcess.HasExited)
                    {
                        System.Windows.MessageBox.Show("Close the game first before re-patching.", "Codex Client");
                        return;
                    }
                    try { System.Windows.MessageBox.Show(GamePatcher.EnsurePatched(_managedDir, true), "Codex Client"); }
                    catch (Exception ex) { System.Windows.MessageBox.Show(ex.Message, "Patch Error"); }
                });
                AddActionButton("Restore Original Game DLL", () =>
                {
                    MenuPopup.IsOpen = false;
                    if (_gameProcess != null && !_gameProcess.HasExited)
                    {
                        System.Windows.MessageBox.Show("Close the game first before restoring the original DLL.", "Codex Client");
                        return;
                    }
                    bool ok = GamePatcher.RestoreOriginal(_managedDir);
                    System.Windows.MessageBox.Show(ok ? "Original Assembly-CSharp.dll restored." : "Backup file (.bak) not found.", "Codex Client");
                });
                break;
        }
    }

    private void AddSection(string title)
    {
        MenuPopupContent.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = (SolidColorBrush)FindResource("TextHint"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 2, 0, 6)
        });
    }

    private void AddHint(string text)
    {
        MenuPopupContent.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = (SolidColorBrush)FindResource("TextMuted"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 8)
        });
    }

    private void AddDivider()
    {
        MenuPopupContent.Children.Add(new Border
        {
            Height = 1,
            Background = (SolidColorBrush)FindResource("CardBorder"),
            Margin = new Thickness(0, 8, 0, 8)
        });
    }

    private void AddToggleRow(string label, string subtitle, string key)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 4, 2, 4) };
        var toggle = new ToggleButton
        {
            Style = (Style)FindResource("PillToggle"),
            IsChecked = IsTrue(key),
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.Click += (_, _) => SendSet(key, toggle.IsChecked == true);
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);

        var textStack = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        textStack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (SolidColorBrush)FindResource("TextMain"),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium
        });
        if (!string.IsNullOrEmpty(subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                Foreground = (SolidColorBrush)FindResource("TextHint"),
                FontSize = 10.5
            });
        }
        row.Children.Add(textStack);
        MenuPopupContent.Children.Add(row);
    }

    private void AddVoiceToggleRow(string label, string stateKey, string voiceCmd)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 4, 2, 4) };
        var toggle = new ToggleButton
        {
            Style = (Style)FindResource("PillToggle"),
            IsChecked = IsTrue(stateKey),
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.Click += (_, _) => _pipe?.Send("voice", voiceCmd, toggle.IsChecked == true ? "1" : "0");
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);

        row.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (SolidColorBrush)FindResource("TextMain"),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });
        MenuPopupContent.Children.Add(row);
    }

    private void AddInlineInput(string placeholder, string key)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 4, 2, 6) };
        var apply = new System.Windows.Controls.Button
        {
            Content = "Save",
            Style = (Style)FindResource("CardBtn"),
            Height = 34,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(6, 0, 0, 0)
        };
        var box = new System.Windows.Controls.TextBox
        {
            Style = (Style)FindResource("CardInput"),
            Text = GetVal(key),
            ToolTip = placeholder,
            Focusable = true
        };
        void Save()
        {
            string val = box.Text.Trim();
            _state[key] = val;
            _pipe?.Send("set", key, val);
            apply.Content = "Saved";
            apply.Background = (SolidColorBrush)FindResource("AccentGreen");
            var resetTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            resetTimer.Tick += (_, _) =>
            {
                resetTimer.Stop();
                apply.Content = "Save";
                apply.Background = (SolidColorBrush)new BrushConverter().ConvertFromString("#3A3A3C")!;
            };
            resetTimer.Start();
        }
        // Transfer Win32 keyboard focus from embedded Unity HWND to the WPF Popup HwndSource
        box.PreviewMouseDown += (_, _) =>
        {
            if (PresentationSource.FromVisual(box) is System.Windows.Interop.HwndSource src)
                Win32Interop.FocusPopupWindow(src.Handle, _gameHwnd);
            Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
                Keyboard.Focus(box);
                box.CaretIndex = box.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
        };
        apply.Click += (_, _) => Save();
        box.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter)
            {
                Save();
                ke.Handled = true;
            }
            else if (ke.Key == Key.Escape)
            {
                MenuPopup.IsOpen = false;
                ke.Handled = true;
            }
        };

        DockPanel.SetDock(apply, Dock.Right);
        row.Children.Add(apply);
        row.Children.Add(box);
        MenuPopupContent.Children.Add(row);
    }

    private void AddActionButton(string label, Action onClick, string bgHex = null)
    {
        var btn = new System.Windows.Controls.Button
        {
            Content = label,
            Style = (Style)FindResource("CardBtn"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 2, 0, 2)
        };
        if (!string.IsNullOrEmpty(bgHex))
            btn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(bgHex)!;
        btn.Click += (_, _) => onClick();
        MenuPopupContent.Children.Add(btn);
    }

    private void AddSegmentedModes((string Label, string Mode)[] options)
    {
        string current = GetVal("lootMode");
        var grid = new UniformGrid { Columns = options.Length, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var (label, mode) in options)
        {
            bool active = current.Equals(mode, StringComparison.OrdinalIgnoreCase);
            var btn = new System.Windows.Controls.Button
            {
                Content = label,
                Style = (Style)FindResource("CardBtn"),
                Margin = new Thickness(2, 0, 2, 0),
                Background = active
                    ? (SolidColorBrush)FindResource("AccentGreen")
                    : (SolidColorBrush)new BrushConverter().ConvertFromString("#34343D")!
            };
            btn.Click += (_, _) =>
            {
                _state["lootMode"] = mode;
                _pipe?.Send("set", "lootMode", mode);
                MenuPopupContent.Children.Clear();
                BuildPopupContent("BtnLoot");
            };
            grid.Children.Add(btn);
        }
        MenuPopupContent.Children.Add(grid);
    }

    private void AddVolumeRow()
    {
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 2) };
        foreach (string v in new[] { "0.5", "1.0", "1.5", "2.0" })
        {
            var btn = new System.Windows.Controls.Button
            {
                Content = $"{float.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * 100:0}%",
                Style = (Style)FindResource("CardBtn"),
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(4, 5, 4, 5)
            };
            btn.Click += (_, _) => _pipe?.Send("voice", "volume", v);
            grid.Children.Add(btn);
        }
        MenuPopupContent.Children.Add(grid);
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        await PrepareAndLaunchAsync();
    }

    private async void BtnSelectFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select the AdventureQuest Worlds Unity Playtest folder"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            if (GameLocator.IsValidGameRoot(dlg.SelectedPath))
            {
                GameLocator.SaveGameRoot(dlg.SelectedPath);
                await PrepareAndLaunchAsync();
            }
            else
            {
                System.Windows.MessageBox.Show("Invalid folder. It must contain AdventureQuest Worlds Infinity.exe and Managed\\Assembly-CSharp.dll.", "Codex Client");
            }
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _resizeTimer.Stop();
        _pipe?.Dispose();
        try
        {
            if (_gameProcess != null && !_gameProcess.HasExited)
                _gameProcess.Kill(entireProcessTree: true);
        }
        catch { }
        Win32Interop.CloseJob(_gameJob);
        _gameJob = IntPtr.Zero;
    }
}

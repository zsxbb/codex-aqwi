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
    private long _lastUiHeartbeatTicks = Stopwatch.GetTimestamp();
    private long _lastFocusMs;
    private bool _trackerRunning;
    private System.Windows.Threading.DispatcherTimer _heartbeatTimer;
    private System.Windows.Controls.Button _activeMenuBtn;
    private Window _menuWindow;
    private StackPanel _menuContent;
    private long _menuClosedAtMs;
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
        GamePanel.MouseDown += (_, _) =>
        {
            CloseMenu();
            FocusGame();
        };
        GamePanel.GotFocus += (_, _) => FocusGame();
        LocationChanged += (_, _) => CloseMenu();
        SizeChanged += (_, _) => CloseMenu();
        Activated += (_, _) =>
        {
            AppLogger.Info("Window Activated");
            NotifyGameActive();
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PreviewKeyUp += MainWindow_PreviewKeyUp;

        StartUiFreezeTracker();
    }

    private void StartUiFreezeTracker()
    {
        _trackerRunning = true;
        _heartbeatTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _heartbeatTimer.Tick += (_, _) =>
        {
            System.Threading.Interlocked.Exchange(ref _lastUiHeartbeatTicks, Stopwatch.GetTimestamp());
        };
        _heartbeatTimer.Start();

        Task.Run(async () =>
        {
            bool wasFrozen = false;
            long freezeStartTicks = 0;
            while (_trackerRunning)
            {
                await Task.Delay(200);
                long now = Stopwatch.GetTimestamp();
                long last = System.Threading.Interlocked.Read(ref _lastUiHeartbeatTicks);
                double stallMs = (now - last) * 1000.0 / Stopwatch.Frequency;

                if (stallMs > 600 && !wasFrozen)
                {
                    wasFrozen = true;
                    freezeStartTicks = last;
                    string msg = $"UI_FREEZE_START stall={stallMs:0}ms gameReady={_gameReady} hwnd={_gameHwnd}";
                    AppLogger.Warn(msg);
                    AppLogger.Crash(msg);
                }
                else if (stallMs <= 300 && wasFrozen)
                {
                    double totalMs = (now - freezeStartTicks) * 1000.0 / Stopwatch.Frequency;
                    wasFrozen = false;
                    string msg = $"UI_FREEZE_END duration={totalMs:0}ms gameReady={_gameReady}";
                    AppLogger.Warn(msg);
                    AppLogger.Crash(msg);
                }
            }
        });
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (IsMenuOpen)
        {
            if (e.Key == Key.Escape)
            {
                CloseMenu();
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
        if (IsMenuOpen) return;
        if (_gameHwnd == IntPtr.Zero || !Win32Interop.IsWindow(_gameHwnd)) return;

        int vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        if (vk != 0 && (e.Key == Key.Enter || e.Key == Key.Return || e.Key == Key.Escape ||
                        e.Key == Key.Tab || e.Key == Key.Space || e.Key == Key.Back))
        {
            Win32Interop.ForwardKeyToWindow(_gameHwnd, vk, true);
            e.Handled = true;
        }
    }

    private bool IsMenuOpen => _menuWindow != null && _menuWindow.IsVisible;

    private StackPanel MenuPopupContent => _menuContent;

    private void NotifyGameActive()
    {
        if (!_gameReady || IsMenuOpen || WindowState == WindowState.Minimized || OverlayPanel.Visibility == Visibility.Visible) return;
        IntPtr hwnd = _gameHwnd;
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return;
        // Async PostMessage only — never blocks WPF UI thread with AttachThreadInput on Window.Activated
        Win32Interop.PostMessage(hwnd, Win32Interop.WM_ACTIVATE, (IntPtr)Win32Interop.WA_ACTIVE, IntPtr.Zero);
    }

    private void FocusGame()
    {
        if (!_gameReady || IsMenuOpen || OverlayPanel.Visibility == Visibility.Visible) return;
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastFocusMs < 250) return;
        _lastFocusMs = nowMs;

        IntPtr hwnd = _gameHwnd;
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return;
        IntPtr mainHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        // Clear WPF logical focus so closed menus never keep keyboard capture
        Keyboard.ClearFocus();
        Task.Run(() =>
        {
            if (!Win32Interop.IsWindowResponsive(hwnd, 80)) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_gameReady && !IsMenuOpen && _gameHwnd == hwnd)
                    Win32Interop.RestoreGameFocus(mainHwnd, hwnd);
            }, System.Windows.Threading.DispatcherPriority.Input);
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

        var stageText = new TextBlock
        {
            Text = "Connecting...",
            Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F2F2F7")),
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var bar = new System.Windows.Controls.ProgressBar
        {
            Height = 8,
            Minimum = 0,
            Maximum = 100,
            IsIndeterminate = true,
            Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3A3A3C")),
            Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#30D158")),
            BorderThickness = new Thickness(0)
        };
        var detailText = new TextBlock
        {
            Text = "Preparing download...",
            Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#AEAEB2")),
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var progressWin = new Window
        {
            Title = $"Updating to {info.TagName}",
            Owner = this,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Content = new Border
            {
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#242426")),
                BorderBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#44444A")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 16, 18, 16),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"Updating Codex Infinity {info.TagName}",
                            Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F2F2F7")),
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            Margin = new Thickness(0, 0, 0, 6)
                        },
                        stageText,
                        bar,
                        detailText
                    }
                }
            }
        };

        var progress = new Progress<UpdateProgress>(p =>
        {
            stageText.Text = p.Stage;
            bar.IsIndeterminate = p.IsIndeterminate;
            if (!p.IsIndeterminate)
            {
                bar.Value = p.Percent;
                BtnUpdate.Content = $"Downloading {p.Percent}%";
            }
            if (p.TotalBytes > 0)
            {
                double recMb = p.BytesReceived / (1024.0 * 1024.0);
                double totMb = p.TotalBytes / (1024.0 * 1024.0);
                detailText.Text = $"{recMb:F1} MB / {totMb:F1} MB • {p.Percent}%";
            }
            else if (p.BytesReceived > 0)
            {
                double recMb = p.BytesReceived / (1024.0 * 1024.0);
                detailText.Text = $"{recMb:F1} MB downloaded";
            }
            else
            {
                detailText.Text = "Please wait...";
            }
        });

        try
        {
            BtnUpdate.IsEnabled = false;
            BtnUpdate.Content = "Downloading 0%";
            progressWin.Show();
            await AutoUpdater.DownloadAndApplyUpdateAsync(info, progress);
            progressWin.Close();
            Close();
        }
        catch (Exception ex)
        {
            progressWin.Close();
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
        LoadingHint.Visibility = Visibility.Visible;
        _gameReady = false;
        // Keep GameHost Collapsed during startup so WindowsFormsHost airspace never hides OverlayPanel
        GameHost.Visibility = Visibility.Collapsed;
        OverlayPanel.Visibility = Visibility.Visible;

        AppLogger.SetPhase("LocateGame");
        SetStatus("Locating game...", "#FFD60A");
        OverlayStatus.Text = "Searching for AdventureQuest Worlds: Infinity installation...";

        _gameRoot = await Task.Run(() => GameLocator.FindGameRoot());
        if (string.IsNullOrEmpty(_gameRoot))
        {
            SetStatus("Game not found", "#FF453A");
            OverlayStatus.Text = "Could not locate AdventureQuest Worlds: Infinity automatically.\nPlease select the folder containing AdventureQuest Worlds Infinity.exe.";
            LoadingBar.Visibility = Visibility.Collapsed;
            LoadingHint.Visibility = Visibility.Collapsed;
            BtnSelectFolder.Visibility = Visibility.Visible;
            return;
        }

        _managedDir = GameLocator.GetManagedDir(_gameRoot);
        AppLogger.SetPhase("PatchGame");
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
            LoadingBar.Visibility = Visibility.Collapsed;
            LoadingHint.Visibility = Visibility.Collapsed;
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

        // Do not show GameHost yet — keep the WPF splash overlay clearly visible until EmbedGameWindowDeferred
        int initW = Math.Max(860, (int)Math.Min(960, SystemParameters.WorkArea.Width * 0.68));
        int initH = Math.Max(520, (int)Math.Min(560, SystemParameters.WorkArea.Height * 0.68));

        string exePath = GameLocator.GetExePath(_gameRoot);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = _gameRoot,
            // Do NOT pass -parentHWND at boot: Windows merges cross-process input queues during Unity's boot freeze.
            // Launch normally, then reparent cleanly once the Named Pipe connects and Unity's main loop is responsive.
            Arguments = $"-screen-fullscreen 0 -screen-width {initW} -screen-height {initH} -popupwindow",
            UseShellExecute = false
        };
        psi.Environment["CODEX_PIPE"] = _pipeName;
        psi.Environment["CODEX_CRASH_LOG"] = AppLogger.CrashLogFilePath;
        psi.Environment["SteamAppId"] = "1979810";

        try
        {
            AppLogger.SetPhase("LaunchUnity");
            _gameProcess = Process.Start(psi);
            AppLogger.Info($"Unity started PID={_gameProcess?.Id}");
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
        _gameProcess.Exited += (_, _) =>
        {
            int exitCode = 0;
            try { exitCode = _gameProcess.ExitCode; } catch { }
            if (exitCode != 0 && AppLogger.CurrentPhase != "Closing")
            {
                AppLogger.Crash($"UNITY_PROCESS_CRASH exitCode={exitCode} (0x{exitCode:X8}) phase={AppLogger.CurrentPhase}");
            }
            Dispatcher.Invoke(() =>
            {
                _gameHwnd = IntPtr.Zero;
                _gameReady = false;
                GameHost.Visibility = Visibility.Collapsed;
                OverlayPanel.Visibility = Visibility.Visible;
                LoadingBar.Visibility = Visibility.Collapsed;
                LoadingHint.Visibility = Visibility.Collapsed;
                OverlayStatus.Text = exitCode != 0 ? $"Game crashed (exit code 0x{exitCode:X8}). See crash.log." : "Game closed.";
                LoadingBar.Visibility = Visibility.Collapsed;
                BtnLaunch.Visibility = Visibility.Visible;
                LoadingBar.Visibility = Visibility.Collapsed;
                LoadingHint.Visibility = Visibility.Collapsed;
                BtnSelectFolder.Visibility = Visibility.Visible;
                SetStatus(exitCode != 0 ? "Game crashed" : "Game closed", exitCode != 0 ? "#FF453A" : "#AEAEB2");
            });
        };

        SetStatus("Starting Unity...", "#FFD60A");
        OverlayStatus.Text = "Starting AdventureQuest Worlds: Infinity...";

        var proc = _gameProcess;
        _ = Task.Run(async () =>
        {
            var waitSw = Stopwatch.StartNew();
            int lastSec = -1;

            // 1. Wait until the Named Pipe connects (cold boot on first launch can take 40-90s!)
            for (int i = 0; i < 1200; i++)
            {
                if (proc.HasExited) return;
                if (_gameReady) break;

                int sec = (int)waitSw.Elapsed.TotalSeconds;
                if (sec != lastSec)
                {
                    lastSec = sec;
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_gameReady || _gameHwnd != IntPtr.Zero) return;
                        if (sec >= 10)
                        {
                            OverlayStatus.Text = "First launch may take a moment while Unity loads...";
                            LoadingHint.Text = $"Loading game assets.. ({sec}s)";
                        }
                        else
                        {
                            LoadingHint.Text = $"Initializing.. ({sec}s)";
                        }
                    });
                }

                await Task.Delay(100);
            }

            if (proc.HasExited || !_gameReady)
            {
                AppLogger.Warn("Timed out waiting for Named Pipe connection.");
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_gameHwnd != IntPtr.Zero) return;
                    OverlayStatus.Text = "Game took too long to connect.\nTry closing the game window and launching again.";
                    LoadingBar.Visibility = Visibility.Collapsed;
                    LoadingHint.Visibility = Visibility.Collapsed;
                    BtnLaunch.Visibility = Visibility.Visible;
                    SetStatus("Timed out", "#FF453A");
                });
                return;
            }

            await AttachWhenResponsiveAsync(proc);
        });
    }

    private int _attachingFlag;

    private async Task AttachWhenResponsiveAsync(Process proc)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _attachingFlag, 1, 0) != 0)
            return;

        try
        {
            if (_gameHwnd != IntPtr.Zero) return;

            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_gameHwnd != IntPtr.Zero) return;
                OverlayStatus.Text = "Attaching game window...";
                LoadingHint.Text = "Almost ready..";
            });

            // Wait until Unity HWND is STABLY responsive (3 consecutive pings) so SetParent never deadlocks.
            // Fresh 60s window after pipe connects so slow cold boots never leave the game detached.
            IntPtr hwnd = IntPtr.Zero;
            int stablePings = 0;
            for (int i = 0; i < 500; i++)
            {
                if (proc.HasExited || _gameHwnd != IntPtr.Zero) return;
                proc.Refresh();
                IntPtr cand = proc.MainWindowHandle;
                if (cand != IntPtr.Zero && Win32Interop.IsWindowResponsive(cand, 120))
                {
                    stablePings++;
                    if (stablePings >= 3)
                    {
                        hwnd = cand;
                        break;
                    }
                    await Task.Delay(120);
                }
                else
                {
                    stablePings = 0;
                    await Task.Delay(100);
                }
            }

            if (hwnd != IntPtr.Zero)
            {
                AppLogger.SetPhase("AttachUnity");
                AppLogger.Info($"Attaching responsive Unity HWND=0x{hwnd.ToInt64():X}");
                await Dispatcher.InvokeAsync(() => BeginEmbedGameWindow(hwnd), System.Windows.Threading.DispatcherPriority.Normal);
            }
            else
            {
                AppLogger.Warn("Timed out waiting for responsive Unity HWND.");
            }
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _attachingFlag, 0);
        }
    }

    private void BeginEmbedGameWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Interop.IsWindow(hwnd)) return;
        _gameHwnd = hwnd;

        // 1. Expand window and reveal GameHost cleanly on the UI thread FIRST (no cross-process Win32 blocking!)
        ExpandToGameWindow();
        GameHost.Visibility = Visibility.Visible;
        OverlayPanel.Visibility = Visibility.Collapsed;
        LoadingBar.Visibility = Visibility.Collapsed;
        LoadingHint.Visibility = Visibility.Collapsed;

        // Ensure WinForms Panel handle is created on UI thread
        IntPtr panelHandle = GamePanel.Handle;

        // 2. Wait until WPF finishes layout (so GamePanel.ClientSize has the FULL expanded size!),
        //    then strip style + SetParent on a background thread so WPF never freezes.
        Dispatcher.BeginInvoke(() =>
        {
            int w = Math.Max(1, GamePanel.ClientSize.Width);
            int h = Math.Max(1, GamePanel.ClientSize.Height);

            Task.Run(() =>
            {
                if (!Win32Interop.IsWindow(hwnd) || !Win32Interop.IsWindow(panelHandle)) return;

                try
                {
                    int style = Win32Interop.GetWindowLong(hwnd, Win32Interop.GWL_STYLE);
                    style &= ~(Win32Interop.WS_CAPTION | Win32Interop.WS_THICKFRAME | Win32Interop.WS_MINIMIZEBOX | Win32Interop.WS_MAXIMIZEBOX | Win32Interop.WS_SYSMENU | Win32Interop.WS_BORDER);
                    style |= Win32Interop.WS_CHILD;
                    Win32Interop.SetWindowLong(hwnd, Win32Interop.GWL_STYLE, style);
                    Win32Interop.SetParent(hwnd, panelHandle);
                    Win32Interop.SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        0, 0, w, h,
                        Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_FRAMECHANGED | Win32Interop.SWP_SHOWWINDOW | Win32Interop.SWP_ASYNCWINDOWPOS);
                    Win32Interop.PostMessage(hwnd, Win32Interop.WM_ACTIVATE, (IntPtr)Win32Interop.WA_ACTIVE, IntPtr.Zero);
                }
                catch (Exception ex)
                {
                    AppLogger.Crash("AttachUnity SetParent failed", ex);
                }

                Dispatcher.BeginInvoke(() =>
                {
                    RevealGameWindow();
                    _ = Task.Delay(250).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
                    {
                        ResizeGameWindow();
                        FocusGame();
                    }));
                }, System.Windows.Threading.DispatcherPriority.Background);
            });
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool _expandedToGameSize;

    private void ExpandToGameWindow()
    {
        if (_expandedToGameSize) return;
        _expandedToGameSize = true;

        var wa = SystemParameters.WorkArea;
        double targetW = Math.Min(960, wa.Width * 0.68);
        double targetH = Math.Min(600, wa.Height * 0.72);

        ToolbarRow.Height = new GridLength(38);
        TopToolbar.Visibility = Visibility.Visible;
        MinWidth = 860;
        MinHeight = 520;
        ResizeMode = ResizeMode.CanResize;
        Width = targetW;
        Height = targetH;
        Left = wa.Left + (wa.Width - targetW) / 2.0;
        Top = wa.Top + (wa.Height - targetH) / 2.0;
        UpdateLayout();
    }

    private void RevealGameWindow()
    {
        AppLogger.SetPhase("GameReady");
        AppLogger.Info($"RevealGameWindow hwnd=0x{_gameHwnd.ToInt64():X} pipeConnected={_pipe?.IsConnected}");
        ExpandToGameWindow();
        OverlayPanel.Visibility = Visibility.Collapsed;
        LoadingBar.Visibility = Visibility.Collapsed;
        LoadingHint.Visibility = Visibility.Collapsed;
        ResizeGameWindow();
        SetStatus(_pipe?.IsConnected == true ? "Ready" : "Connecting...", _pipe?.IsConnected == true ? "#30D158" : "#FFD60A");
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
                AppLogger.Info("Pipe connected");
                if (_gameHwnd != IntPtr.Zero)
                {
                    RevealGameWindow();
                    FocusGame();
                }
                else
                {
                    SetStatus("Attaching...", "#FFD60A");
                    OverlayStatus.Text = "Attaching game window...";
                    if (_gameProcess != null && !_gameProcess.HasExited)
                    {
                        var proc = _gameProcess;
                        _ = Task.Run(() => AttachWhenResponsiveAsync(proc));
                    }
                }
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
            ToggleSmartMechanic.IsChecked = IsTrue("smartEvade");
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
        // One simple pill controls Auto Attack + Auto Skills + Auto Target + Auto Move + Keep Cell on Death together
        SendSet("autoAttackSlot0", on);
        SendSet("autoSkills", on);
        SendSet("autoMove", on);
        SendSet("keepCellOnDeath", on);
        if (on) SendSet("autoTarget", true);
    }

    private void ToggleInfRange_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        SendSet("infiniteRange", ToggleInfRange.IsChecked == true);
    }

    private void ToggleSmartMechanic_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        SendSet("smartEvade", ToggleSmartMechanic.IsChecked == true);
    }

    private void EnsureMenuWindowCreated()
    {
        if (_menuWindow != null) return;

        _menuContent = new StackPanel();
        var card = new Border
        {
            Background = (SolidColorBrush)FindResource("CardBg"),
            BorderBrush = (SolidColorBrush)FindResource("CardBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11),
            MinWidth = 248,
            MaxWidth = 285,
            Margin = new Thickness(10, 4, 10, 12),
            Child = _menuContent,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.45,
                Color = System.Windows.Media.Colors.Black
            }
        };

        var win = new Window
        {
            Owner = this,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("AppFont"),
            Content = card
        };

        win.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape)
            {
                CloseMenu();
                ke.Handled = true;
            }
        };
        win.Deactivated += (_, _) =>
        {
            // Defer Hide() so Windows finishes the incoming click/taskbar activation without Z-order flicker
            Dispatcher.BeginInvoke(() =>
            {
                if (_menuWindow == win && win.IsVisible && !win.IsActive)
                    CloseMenu(focusGameAfter: false);
            }, System.Windows.Threading.DispatcherPriority.Background);
        };
        win.Closing += (_, ce) =>
        {
            if (_trackerRunning)
            {
                ce.Cancel = true;
                win.Hide();
            }
        };

        _menuWindow = win;
    }

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn) return;

        if (IsMenuOpen && _activeMenuBtn == btn)
        {
            CloseMenu();
            return;
        }
        if (!IsMenuOpen && _activeMenuBtn == btn && Environment.TickCount64 - _menuClosedAtMs < 200)
        {
            _activeMenuBtn = null;
            return;
        }

        if (_activeMenuBtn != null)
            _activeMenuBtn.Background = System.Windows.Media.Brushes.Transparent;

        EnsureMenuWindowCreated();

        _activeMenuBtn = btn;
        btn.Background = (SolidColorBrush)FindResource("PressedBg");

        _menuContent.Children.Clear();
        BuildPopupContent(btn.Name);

        var pt = btn.PointToScreen(new System.Windows.Point(0, btn.ActualHeight + 2));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        _menuWindow.Left = Math.Max(0, (pt.X / dpiX) - 10);
        _menuWindow.Top = Math.Max(0, pt.Y / dpiY);

        if (!_menuWindow.IsVisible)
            _menuWindow.Show();
        _menuWindow.Activate();
    }

    private void CloseMenu(bool focusGameAfter = true)
    {
        if (_activeMenuBtn != null)
        {
            _activeMenuBtn.Background = System.Windows.Media.Brushes.Transparent;
            if (!focusGameAfter)
                _menuClosedAtMs = Environment.TickCount64;
            else
                _activeMenuBtn = null;
        }

        if (_menuWindow != null && _menuWindow.IsVisible)
            _menuWindow.Hide();

        if (focusGameAfter && WindowState != WindowState.Minimized)
        {
            Keyboard.ClearFocus();
            Dispatcher.BeginInvoke(FocusGame, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void BuildPopupContent(string menuName)
    {
        switch (menuName)
        {
            case "BtnCombat":
                AddHint("Auto Attack automatically targets enemies and casts skills.");
                AddSection("TARGETING");
                AddToggleRow("Filter by Monster Name", "Only target listed monsters", "targetByName");
                AddSavedListEditor("Monster or boss name...", "targetSearchNames", "BtnCombat");
                AddActionButton("Clear Current Target", () => _pipe?.Send("action", "clearTarget"));
                AddActionButton("Cancel Battle", () => _pipe?.Send("action", "cancelBattle"), "#4D3335");
                AddDivider();
                AddSection("MOVEMENT");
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
                AddSavedListEditor("Drop or item name...", "lootSearchNames", "BtnLoot");
                break;

            case "BtnVoice":
                bool vOn = IsTrue("voiceOn");
                AddHint($"Status: {GetVal("voiceStatus")} • {GetVal("peers")} peer(s) in room");
                AddActionButton(vOn ? "Disconnect Voice Chat" : "Connect Voice Chat", () =>
                {
                    _pipe?.Send("voice", "toggle", vOn ? "0" : "1");
                    CloseMenu();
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
                        CloseMenu();
                        _ = PromptAndApplyUpdateAsync(_availableUpdate);
                    }, "#0A84FF");
                    AddDivider();
                }
                AddSection($"CODEX INFINITY v{AutoUpdater.CurrentVersion}");
                AddActionButton("Check for Updates", async () =>
                {
                    CloseMenu();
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
                AddActionButton("Print Map Information in Chat", () => { _pipe?.Send("action", "mapInfo"); CloseMenu(); });
                AddActionButton("List Room Cells in Chat", () => { _pipe?.Send("action", "listCells"); CloseMenu(); });
                AddActionButton("Open Developer Console", () => { _pipe?.Send("action", "devConsole"); CloseMenu(); });
                AddDivider();
                AddSection("MAINTENANCE");
                AddActionButton("Reset All Features", () => { _pipe?.Send("action", "resetAll"); CloseMenu(); });
                AddActionButton("Open Game Folder", () =>
                {
                    if (!string.IsNullOrEmpty(_gameRoot) && Directory.Exists(_gameRoot))
                        Process.Start(new ProcessStartInfo("explorer.exe", _gameRoot) { UseShellExecute = true });
                    CloseMenu();
                });
                AddActionButton("Open Log File", () =>
                {
                    CloseMenu();
                    AppLogger.Info("Opened log file from menu.");
                    if (File.Exists(AppLogger.LogFilePath))
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{AppLogger.LogFilePath}\"") { UseShellExecute = true });
                    else
                        System.Windows.MessageBox.Show($"No log file created yet.\nPath: {AppLogger.LogFilePath}", "Codex Infinity");
                });
                AddActionButton("Re-Patch Game DLL", () =>
                {
                    CloseMenu();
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
                    CloseMenu();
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
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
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
                CloseMenu();
                ke.Handled = true;
            }
        };

        DockPanel.SetDock(apply, Dock.Right);
        row.Children.Add(apply);
        row.Children.Add(box);
        MenuPopupContent.Children.Add(row);
    }

    private List<string> ParseSavedList(string key)
    {
        string raw = GetVal(key);
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (string part in raw.Split(','))
        {
            string trimmed = part.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                list.Add(trimmed);
        }
        return list;
    }

    private void SaveList(string key, List<string> items)
    {
        string joined = string.Join(", ", items);
        _state[key] = joined;
        _pipe?.Send("set", key, joined);
    }

    private void AddSavedListEditor(string placeholder, string key, string menuName)
    {
        var items = ParseSavedList(key);

        // Input row + Add button
        var inputRow = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 4, 2, 6) };
        var addBtn = new System.Windows.Controls.Button
        {
            Content = "Add",
            Style = (Style)FindResource("CardBtn"),
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(6, 0, 0, 0)
        };
        var box = new System.Windows.Controls.TextBox
        {
            Style = (Style)FindResource("CardInput"),
            ToolTip = placeholder,
            Focusable = true
        };

        void RefreshPopup()
        {
            MenuPopupContent.Children.Clear();
            BuildPopupContent(menuName);
        }

        void AddEntry()
        {
            string raw = box.Text.Trim();
            if (string.IsNullOrEmpty(raw)) return;
            var current = ParseSavedList(key);
            bool changed = false;
            foreach (string part in raw.Split(','))
            {
                string trimmed = part.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !current.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    current.Add(trimmed);
                    changed = true;
                }
            }
            if (changed) SaveList(key, current);
            RefreshPopup();
        }

        addBtn.Click += (_, _) => AddEntry();
        box.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter)
            {
                AddEntry();
                ke.Handled = true;
            }
            else if (ke.Key == Key.Escape)
            {
                CloseMenu();
                ke.Handled = true;
            }
        };

        DockPanel.SetDock(addBtn, Dock.Right);
        inputRow.Children.Add(addBtn);
        inputRow.Children.Add(box);
        MenuPopupContent.Children.Add(inputRow);

        // Scrollable saved items list
        var listContainer = new Border
        {
            Background = (SolidColorBrush)FindResource("InputBg"),
            BorderBrush = (SolidColorBrush)FindResource("InputBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6),
            Margin = new Thickness(2, 0, 2, 6)
        };

        if (items.Count == 0)
        {
            listContainer.Child = new TextBlock
            {
                Text = "No saved names yet.",
                Foreground = (SolidColorBrush)FindResource("TextHint"),
                FontSize = 11.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 8)
            };
        }
        else
        {
            var stack = new StackPanel();
            foreach (string entry in items)
            {
                string captured = entry;
                var row = new DockPanel
                {
                    LastChildFill = true,
                    Margin = new Thickness(0, 2, 0, 2)
                };
                var itemCard = new Border
                {
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(44, 44, 46)),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 4, 4, 4)
                };
                var removeBtn = new System.Windows.Controls.Button
                {
                    Content = "✕",
                    Width = 22,
                    Height = 22,
                    FontSize = 11,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Foreground = (SolidColorBrush)FindResource("TextMuted"),
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = $"Remove {captured}"
                };
                removeBtn.Click += (_, _) =>
                {
                    var updated = ParseSavedList(key);
                    updated.RemoveAll(x => x.Equals(captured, StringComparison.OrdinalIgnoreCase));
                    SaveList(key, updated);
                    RefreshPopup();
                };
                DockPanel.SetDock(removeBtn, Dock.Right);
                row.Children.Add(removeBtn);
                row.Children.Add(new TextBlock
                {
                    Text = captured,
                    Foreground = (SolidColorBrush)FindResource("TextMain"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                itemCard.Child = row;
                stack.Children.Add(itemCard);
            }

            listContainer.Child = new ScrollViewer
            {
                Content = stack,
                MaxHeight = 132,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }

        MenuPopupContent.Children.Add(listContainer);

        // Footer with count and Clear All button
        if (items.Count > 0)
        {
            var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(4, 0, 2, 6) };
            var clearBtn = new System.Windows.Controls.Button
            {
                Content = "Clear All",
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 69, 58)),
                BorderThickness = new Thickness(0),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false
            };
            clearBtn.Click += (_, _) =>
            {
                SaveList(key, new List<string>());
                RefreshPopup();
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            footer.Children.Add(clearBtn);
            footer.Children.Add(new TextBlock
            {
                Text = $"{items.Count} saved",
                Foreground = (SolidColorBrush)FindResource("TextHint"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            MenuPopupContent.Children.Add(footer);
        }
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
        AppLogger.SetPhase("Closing");
        _trackerRunning = false;
        if (_menuWindow != null)
        {
            try { _menuWindow.Close(); } catch { }
            _menuWindow = null;
        }
        _heartbeatTimer?.Stop();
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

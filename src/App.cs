using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopPinWidget.Models;
using DesktopPinWidget.Native;
using DesktopPinWidget.Services;
using DesktopPinWidget.UI;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace DesktopPinWidget
{
    public class DesktopPinApp : Application
    {
        private const int HotkeyToggleAllId = 9001;
        private const int HotkeyUnlockAllId = 9002;
        private const uint VK_H = 0x48;
        private const uint VK_L = 0x4C;

        private readonly List<PinWidgetWindow> _widgets = new List<PinWidgetWindow>();
        private AppConfig _config;
        private string _initialConfigSnapshot;
        private bool _autoSaveEnabled = true;
        private bool _skipSaveOnExit;
        private TrayManager _tray;
        private HwndSource _messageHost;
        private uint _taskbarCreatedMsg;
        private DispatcherTimer _saveDebounceTimer;
        private DispatcherTimer _desktopLayerWatchTimer;
        private bool _lastDesktopIconsVisible;

        [STAThread]
        public static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "DesktopPinWidget_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("桌面贴图小组件已在后台运行，请在系统托盘中查看。", "桌面贴图小组件", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                DesktopPinApp app = new DesktopPinApp();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.Run();
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _saveDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _saveDebounceTimer.Tick += delegate
            {
                _saveDebounceTimer.Stop();
                SaveConfigNow();
            };

            _autoSaveEnabled = ConfigStore.IsAutoSaveEnabled();
            _initialConfigSnapshot = ConfigStore.ReadRawSnapshot();
            _config = ConfigStore.Load();

            SetupMessageHost();
            SetupTray();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SessionEnding += delegate
            {
                if (!_skipSaveOnExit && _autoSaveEnabled)
                {
                    SaveConfigNow();
                }
            };

            if (_config.Widgets.Count == 0)
            {
                PinWidgetConfig first = PinWidgetConfig.CreateDefault(0);
                _config.Widgets.Add(first);
                if (_autoSaveEnabled)
                {
                    SaveConfigNow();
                }
                _tray.ShowBalloon("桌面贴图小组件已启动", "右键贴图可选择图片文件夹、切换自由/图标网格模式。托盘图标可随时管理。");
            }

            foreach (PinWidgetConfig wc in _config.Widgets)
            {
                CreateAndShowWidget(wc);
            }

            if (_config.AllHidden)
            {
                ApplyAllVisibility(true);
            }
            else
            {
                // Auto-start safety: re-sync desktop shell layers once Explorer finishes settling after boot
                DispatcherTimer bootSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                bootSyncTimer.Tick += delegate
                {
                    bootSyncTimer.Stop();
                    foreach (PinWidgetWindow w in _widgets)
                    {
                        if (!w.IsInteracting)
                        {
                            w.RefreshDesktopAttachment();
                            w.RefreshGridMetrics();
                        }
                    }
                };
                bootSyncTimer.Start();
            }

            // Watch only for "Show desktop icons" toggling OFF -> ON so grid occupancy re-syncs
            _lastDesktopIconsVisible = Win32Desktop.AreDesktopIconsVisible();
            _desktopLayerWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _desktopLayerWatchTimer.Tick += delegate
            {
                if (_config == null || _config.AllHidden) return;

                bool hasGridWidget = false;
                foreach (PinWidgetWindow w in _widgets)
                {
                    if (w.Config.PlacementMode == PlacementMode.DesktopIconGrid && w.IsVisible)
                    {
                        hasGridWidget = true;
                        break;
                    }
                }
                if (!hasGridWidget) return;

                bool iconsVisible = Win32Desktop.AreDesktopIconsVisible();
                bool toggledOn = (!_lastDesktopIconsVisible && iconsVisible);
                _lastDesktopIconsVisible = iconsVisible;

                if (toggledOn)
                {
                    foreach (PinWidgetWindow w in _widgets)
                    {
                        if (w.Config.PlacementMode == PlacementMode.DesktopIconGrid && w.IsVisible && !w.IsInteracting)
                        {
                            w.RefreshDesktopAttachment();
                            w.RefreshGridMetrics();
                        }
                    }
                }
            };
            _desktopLayerWatchTimer.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_desktopLayerWatchTimer != null)
            {
                _desktopLayerWatchTimer.Stop();
            }
            try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
            if (!_skipSaveOnExit && _autoSaveEnabled)
            {
                SaveConfigNow();
            }
            TeardownMessageHost();
            if (_tray != null)
            {
                _tray.Dispose();
                _tray = null;
            }
            base.OnExit(e);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General && _tray != null)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_tray != null) _tray.RefreshThemeIcon();
                }), DispatcherPriority.Background);
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                foreach (PinWidgetWindow w in _widgets)
                {
                    w.RefreshDesktopAttachment();
                    w.RefreshGridMetrics();
                }
            }), DispatcherPriority.Background);
        }

        private void SetupTray()
        {
            _tray = new TrayManager();
            _tray.UpdateHiddenState(_config.AllHidden);
            _tray.UpdateGridOccupancyState(_config.GridOccupancyEnabled);

            _tray.NewWidgetRequested += delegate
            {
                PinWidgetConfig cfg = PinWidgetConfig.CreateDefault(_widgets.Count);
                _config.Widgets.Add(cfg);
                if (_config.AllHidden)
                {
                    _config.AllHidden = false;
                    ApplyAllVisibility(false);
                }
                CreateAndShowWidget(cfg);
                ScheduleSaveConfig();
            };

            _tray.ToggleAllVisibilityRequested += delegate
            {
                ToggleAllVisibility();
            };

            _tray.UnlockAllClickThroughRequested += delegate
            {
                UnlockAllClickThrough();
            };

            _tray.RestoreWallpaperLayerRequested += delegate
            {
                int restored = 0;
                foreach (PinWidgetWindow w in _widgets)
                {
                    if (w.Config.PlacementMode == PlacementMode.Free && w.Config.LayerMode == LayerMode.WallpaperBackground)
                    {
                        w.RestoreFromWallpaperLayer();
                        restored++;
                    }
                }
                _tray.ShowBalloon("背景图层管理", restored > 0
                    ? string.Format("已将 {0} 个背景图层贴图切回桌面层，现在可以直接拖动编辑。", restored)
                    : "当前没有位于背景图层的贴图。");
            };

            _tray.RefreshGridRequested += delegate
            {
                foreach (PinWidgetWindow w in _widgets)
                {
                    w.RefreshDesktopAttachment();
                    w.RefreshGridMetrics();
                }
                _tray.ShowBalloon("已刷新网格", "已同步当前桌面图标网格尺寸并重新对齐。");
            };

            _tray.GridOccupancyToggled += delegate(bool enabled)
            {
                SetGridOccupancyEnabled(enabled);
            };

            _tray.AutoSaveToggled += delegate(bool enabled)
            {
                _autoSaveEnabled = enabled;
                ConfigStore.SetAutoSaveEnabled(enabled);
                if (enabled)
                {
                    SaveConfigNow();
                    _tray.ShowBalloon("自动保存已开启", "贴图改动将自动保存到：" + ConfigStore.ConfigFilePath);
                }
                else
                {
                    _tray.ShowBalloon("自动保存已关闭", "后续改动不会自动写入磁盘，可通过托盘「立即保存配置」手动保存。");
                }
            };

            _tray.SaveConfigNowRequested += delegate
            {
                bool ok = ConfigStore.Save(_config);
                if (ok)
                {
                    _initialConfigSnapshot = ConfigStore.ReadRawSnapshot();
                    _tray.ShowBalloon("配置已保存", "已保存至：" + ConfigStore.ConfigFilePath);
                }
                else
                {
                    MessageBox.Show("保存配置失败，请检查路径权限：" + ConfigStore.ConfigFilePath, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };

            _tray.ReloadConfigRequested += delegate
            {
                ReloadWidgetsFromFile(ConfigStore.ConfigFilePath, true);
            };

            _tray.LoadConfigFromFileRequested += delegate
            {
                using (WinForms.OpenFileDialog dlg = new WinForms.OpenFileDialog())
                {
                    dlg.Title = "选择要读取的贴图配置文件";
                    dlg.Filter = "JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                    if (Directory.Exists(ConfigStore.ConfigDirectory))
                    {
                        dlg.InitialDirectory = ConfigStore.ConfigDirectory;
                    }
                    if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        ReloadWidgetsFromFile(dlg.FileName, false);
                    }
                }
            };

            _tray.SaveConfigAsRequested += delegate
            {
                using (WinForms.SaveFileDialog dlg = new WinForms.SaveFileDialog())
                {
                    dlg.Title = "将当前贴图配置另存为";
                    dlg.Filter = "JSON 配置文件 (*.json)|*.json";
                    dlg.FileName = "desktop_pins_backup.json";
                    if (Directory.Exists(ConfigStore.ConfigDirectory))
                    {
                        dlg.InitialDirectory = ConfigStore.ConfigDirectory;
                    }
                    if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        if (ConfigStore.SaveTo(dlg.FileName, _config))
                        {
                            _tray.ShowBalloon("配置已导出", "已另存为：" + dlg.FileName);
                        }
                        else
                        {
                            MessageBox.Show("导出配置失败，请检查路径写入权限。", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    }
                }
            };

            _tray.ChangeConfigPathRequested += delegate
            {
                ChangeConfigSaveLocation();
            };

            _tray.OpenConfigFolderRequested += delegate
            {
                try
                {
                    string file = ConfigStore.ConfigFilePath;
                    if (File.Exists(file))
                    {
                        Process.Start("explorer.exe", "/select,\"" + file + "\"");
                    }
                    else
                    {
                        string dir = ConfigStore.ConfigDirectory;
                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        Process.Start("explorer.exe", "\"" + dir + "\"");
                    }
                }
                catch
                {
                }
            };

            _tray.ResetAllConfigRequested += delegate
            {
                ResetAllConfiguration();
            };

            _tray.ExitRequested += delegate
            {
                CloseAllWidgetsAndShutdown(true);
            };

            _tray.ExitWithoutSavingRequested += delegate
            {
                CloseAllWidgetsAndShutdown(false);
            };
        }

        private void SetupMessageHost()
        {
            HwndSourceParameters p = new HwndSourceParameters("DesktopPinWidget_Host")
            {
                Width = 0,
                Height = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = 0
            };
            _messageHost = new HwndSource(p);
            _messageHost.AddHook(HostWndProc);

            _taskbarCreatedMsg = Win32Desktop.RegisterWindowMessage("TaskbarCreated");

            Win32Desktop.RegisterHotKey(
                _messageHost.Handle,
                HotkeyToggleAllId,
                Win32Desktop.MOD_CONTROL | Win32Desktop.MOD_ALT | Win32Desktop.MOD_NOREPEAT,
                VK_H);

            Win32Desktop.RegisterHotKey(
                _messageHost.Handle,
                HotkeyUnlockAllId,
                Win32Desktop.MOD_CONTROL | Win32Desktop.MOD_ALT | Win32Desktop.MOD_NOREPEAT,
                VK_L);
        }

        private void TeardownMessageHost()
        {
            if (_messageHost != null)
            {
                try
                {
                    Win32Desktop.UnregisterHotKey(_messageHost.Handle, HotkeyToggleAllId);
                    Win32Desktop.UnregisterHotKey(_messageHost.Handle, HotkeyUnlockAllId);
                    _messageHost.Dispose();
                }
                catch { }
                _messageHost = null;
            }
        }

        private IntPtr HostWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Desktop.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HotkeyToggleAllId)
                {
                    ToggleAllVisibility();
                    handled = true;
                }
                else if (id == HotkeyUnlockAllId)
                {
                    UnlockAllClickThrough();
                    handled = true;
                }
            }
            else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
            {
                // Explorer restarted: re-attach icon-layer widgets after desktop shell settles
                DispatcherTimer reattachTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                reattachTimer.Tick += delegate
                {
                    reattachTimer.Stop();
                    foreach (PinWidgetWindow w in _widgets)
                    {
                        w.RefreshDesktopAttachment();
                    }
                };
                reattachTimer.Start();
            }
            return IntPtr.Zero;
        }

        private void CreateAndShowWidget(PinWidgetConfig cfg)
        {
            PinWidgetWindow win = new PinWidgetWindow(cfg);
            win.IsGridOccupancyEnabledProvider = delegate { return _config == null || _config.GridOccupancyEnabled; };
            win.OtherGridFramesProvider = GetOtherGridFrames;
            win.GridOccupancyToggleRequested += delegate(bool enabled) { SetGridOccupancyEnabled(enabled); };
            win.ConfigChanged += delegate { ScheduleSaveConfig(); };
            win.DuplicateRequested += delegate(PinWidgetWindow source)
            {
                PinWidgetConfig copy = source.Config.CloneForNew(_widgets.Count);
                _config.Widgets.Add(copy);
                CreateAndShowWidget(copy);
                ScheduleSaveConfig();
            };
            win.CloseRequested += delegate(PinWidgetWindow target)
            {
                _widgets.Remove(target);
                _config.Widgets.Remove(target.Config);
                target.Close();
                ScheduleSaveConfig();
            };

            _widgets.Add(win);
            win.Show();
        }

        private List<GridRect> GetOtherGridFrames(PinWidgetWindow self, string monitorDeviceName)
        {
            string targetMonitor = string.IsNullOrEmpty(monitorDeviceName)
                ? WinForms.Screen.PrimaryScreen.DeviceName
                : monitorDeviceName;

            List<GridRect> list = new List<GridRect>();
            foreach (PinWidgetWindow w in _widgets)
            {
                if (w == self || !w.IsVisible) continue;
                if (w.Config.PlacementMode != PlacementMode.DesktopIconGrid) continue;

                string wMonitor = string.IsNullOrEmpty(w.Config.MonitorDeviceName)
                    ? WinForms.Screen.PrimaryScreen.DeviceName
                    : w.Config.MonitorDeviceName;
                if (!string.Equals(wMonitor, targetMonitor, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                list.Add(new GridRect
                {
                    Col = w.Config.GridCol,
                    Row = w.Config.GridRow,
                    Cols = w.Config.GridCols,
                    Rows = w.Config.GridRows
                });
            }
            return list;
        }

        private void SetGridOccupancyEnabled(bool enabled)
        {
            if (_config == null) return;
            _config.GridOccupancyEnabled = enabled;
            if (_tray != null)
            {
                _tray.UpdateGridOccupancyState(enabled);
            }
            if (enabled)
            {
                foreach (PinWidgetWindow w in _widgets)
                {
                    if (w.Config.PlacementMode == PlacementMode.DesktopIconGrid && w.IsVisible)
                    {
                        w.RefreshGridMetrics();
                    }
                }
            }
            ScheduleSaveConfig();
            if (_tray != null)
            {
                _tray.ShowBalloon("网格占位防重叠", enabled
                    ? "已开启：桌面图标与网格图框、图框与图框之间互不重叠。"
                    : "已关闭：网格图框可自由重叠摆放。");
            }
        }

        private void ToggleAllVisibility()
        {
            _config.AllHidden = !_config.AllHidden;
            ApplyAllVisibility(_config.AllHidden);
            ScheduleSaveConfig();
        }

        private void ApplyAllVisibility(bool hidden)
        {
            foreach (PinWidgetWindow w in _widgets)
            {
                if (hidden)
                {
                    w.Hide();
                }
                else
                {
                    w.Show();
                    w.RefreshDesktopAttachment();
                }
            }
            if (_tray != null)
            {
                _tray.UpdateHiddenState(hidden);
            }
        }

        private void UnlockAllClickThrough()
        {
            int count = 0;
            foreach (PinWidgetWindow w in _widgets)
            {
                if (w.Config.IsClickThrough || w.Config.IsLocked)
                {
                    w.SetClickThroughState(false);
                    w.SetLockedState(false);
                    count++;
                }
            }
            ScheduleSaveConfig();
            if (_tray != null)
            {
                _tray.ShowBalloon("已解除鼠标穿透与锁定", count > 0
                    ? string.Format("已恢复 {0} 个贴图的鼠标交互。", count)
                    : "当前所有贴图均处于可交互状态。");
            }
        }

        private void ScheduleSaveConfig()
        {
            if (_skipSaveOnExit || !_autoSaveEnabled) return;
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void SaveConfigNow()
        {
            if (_skipSaveOnExit) return;
            if (_config != null)
            {
                ConfigStore.Save(_config);
            }
        }

        private void ReloadWidgetsFromFile(string filePath, bool isCurrentConfigFile)
        {
            AppConfig loaded;
            string err;
            if (!ConfigStore.TryLoadFrom(filePath, out loaded, out err))
            {
                MessageBox.Show("无法读取配置文件：\n" + filePath + "\n\n原因：" + err, "读取配置失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _saveDebounceTimer.Stop();
            foreach (PinWidgetWindow w in _widgets.ToArray())
            {
                try { w.Close(); } catch { }
            }
            _widgets.Clear();

            _config = loaded;
            if (_config.Widgets.Count == 0)
            {
                _config.Widgets.Add(PinWidgetConfig.CreateDefault(0));
            }

            foreach (PinWidgetConfig wc in _config.Widgets)
            {
                CreateAndShowWidget(wc);
            }

            ApplyAllVisibility(_config.AllHidden);

            if (!isCurrentConfigFile && _autoSaveEnabled)
            {
                SaveConfigNow();
            }
            if (isCurrentConfigFile)
            {
                _initialConfigSnapshot = ConfigStore.ReadRawSnapshot();
            }

            if (_tray != null)
            {
                _tray.UpdateHiddenState(_config.AllHidden);
                _tray.UpdateGridOccupancyState(_config.GridOccupancyEnabled);
                _tray.ShowBalloon("配置已读取", string.Format("已加载 {0} 个贴图窗口。", _config.Widgets.Count));
            }
        }

        private void ChangeConfigSaveLocation()
        {
            using (WinForms.SaveFileDialog dlg = new WinForms.SaveFileDialog())
            {
                dlg.Title = "选择新的配置文件保存位置";
                dlg.Filter = "JSON 配置文件 (*.json)|*.json";
                dlg.FileName = Path.GetFileName(ConfigStore.ConfigFilePath);
                if (Directory.Exists(ConfigStore.ConfigDirectory))
                {
                    dlg.InitialDirectory = ConfigStore.ConfigDirectory;
                }

                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    string newPath = dlg.FileName;
                    ConfigStore.SetCustomConfigPath(newPath);

                    if (File.Exists(newPath))
                    {
                        MessageBoxResult choice = MessageBox.Show(
                            "目标位置已存在配置文件。\n\n• 点击「是」：立即读取目标位置的配置文件\n• 点击「否」：用当前桌面贴图覆盖保存到该位置",
                            "发现已有配置文件",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);

                        if (choice == MessageBoxResult.Yes)
                        {
                            ReloadWidgetsFromFile(newPath, true);
                            return;
                        }
                    }

                    if (ConfigStore.SaveTo(newPath, _config))
                    {
                        _initialConfigSnapshot = ConfigStore.ReadRawSnapshot();
                        _tray.ShowBalloon("已更改保存地址", "后续将自动读取并保存至：\n" + newPath);
                    }
                    else
                    {
                        MessageBox.Show("无法写入到所选路径，请检查文件夹权限。", "更改失败", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void ResetAllConfiguration()
        {
            MessageBoxResult res = MessageBox.Show(
                "确定要重置所有配置吗？\n\n这将会：\n• 删除本地保存的所有贴图布局与偏好设置\n• 恢复默认配置保存路径与自动保存开关\n• 关闭开机自动启动\n• 恢复为一个全新的初始贴图窗口",
                "重置所有配置",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (res != MessageBoxResult.Yes)
            {
                return;
            }

            _saveDebounceTimer.Stop();

            foreach (PinWidgetWindow w in _widgets.ToArray())
            {
                try { w.Close(); } catch { }
            }
            _widgets.Clear();

            ConfigStore.DeleteConfig();
            ConfigStore.SetCustomConfigPath(null);
            ConfigStore.SetAutoSaveEnabled(true);
            _autoSaveEnabled = true;
            Win32Desktop.SetAutoStart(false);

            _config = new AppConfig();
            PinWidgetConfig first = PinWidgetConfig.CreateDefault(0);
            _config.Widgets.Add(first);
            SaveConfigNow();
            _initialConfigSnapshot = ConfigStore.ReadRawSnapshot();

            CreateAndShowWidget(first);

            if (_tray != null)
            {
                _tray.UpdateHiddenState(false);
                _tray.UpdateAutoStartState(false);
                _tray.UpdateAutoSaveState(true);
                _tray.UpdateGridOccupancyState(true);
                _tray.ShowBalloon("已重置所有配置", "所有配置已清空并恢复为初始设置。");
            }
        }

        private void CloseAllWidgetsAndShutdown(bool saveChanges)
        {
            _saveDebounceTimer.Stop();
            if (saveChanges)
            {
                SaveConfigNow();
            }
            else
            {
                _skipSaveOnExit = true;
                ConfigStore.RestoreRawSnapshot(_initialConfigSnapshot);
            }

            foreach (PinWidgetWindow w in _widgets.ToArray())
            {
                try { w.Close(); } catch { }
            }
            _widgets.Clear();
            Shutdown();
        }
    }
}

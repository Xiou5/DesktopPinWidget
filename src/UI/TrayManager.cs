using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DesktopPinWidget.Models;
using DesktopPinWidget.Native;
using Microsoft.Win32;

namespace DesktopPinWidget.UI
{
    public class TrayManager : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _toggleHideItem;
        private readonly ToolStripMenuItem _gridOccupancyItem;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly ToolStripMenuItem _autoSaveItem;

        public event Action NewWidgetRequested;
        public event Action ToggleAllVisibilityRequested;
        public event Action UnlockAllClickThroughRequested;
        public event Action RestoreWallpaperLayerRequested;
        public event Action RefreshGridRequested;
        public event Action<bool> GridOccupancyToggled;
        public event Action<bool> AutoSaveToggled;
        public event Action SaveConfigNowRequested;
        public event Action ReloadConfigRequested;
        public event Action LoadConfigFromFileRequested;
        public event Action SaveConfigAsRequested;
        public event Action ChangeConfigPathRequested;
        public event Action OpenConfigFolderRequested;
        public event Action ResetAllConfigRequested;
        public event Action ExitRequested;
        public event Action ExitWithoutSavingRequested;

        public TrayManager()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem newItem = new ToolStripMenuItem("新建贴图窗口");
            newItem.Click += delegate
            {
                Action h = NewWidgetRequested;
                if (h != null) h();
            };

            _toggleHideItem = new ToolStripMenuItem("一键隐藏全部贴图 (Ctrl+Alt+H)");
            _toggleHideItem.Click += delegate
            {
                Action h = ToggleAllVisibilityRequested;
                if (h != null) h();
            };

            ToolStripMenuItem unlockItem = new ToolStripMenuItem("解除全部鼠标穿透 (Ctrl+Alt+L)");
            unlockItem.Click += delegate
            {
                Action h = UnlockAllClickThroughRequested;
                if (h != null) h();
            };

            ToolStripMenuItem restoreBgItem = new ToolStripMenuItem("将背景图层贴图切回桌面层");
            restoreBgItem.Click += delegate
            {
                Action h = RestoreWallpaperLayerRequested;
                if (h != null) h();
            };

            ToolStripMenuItem refreshGridItem = new ToolStripMenuItem("刷新桌面图标网格对齐");
            refreshGridItem.Click += delegate
            {
                Action h = RefreshGridRequested;
                if (h != null) h();
            };

            _gridOccupancyItem = new ToolStripMenuItem("网格占位防重叠（图标与图框互不重叠）");
            _gridOccupancyItem.CheckOnClick = true;
            _gridOccupancyItem.Checked = true;
            _gridOccupancyItem.Click += delegate
            {
                Action<bool> h = GridOccupancyToggled;
                if (h != null) h(_gridOccupancyItem.Checked);
            };

            _autoStartItem = new ToolStripMenuItem("开机自动启动");
            _autoStartItem.CheckOnClick = true;
            _autoStartItem.Checked = Win32Desktop.IsAutoStartEnabled();
            _autoStartItem.Click += delegate
            {
                Win32Desktop.SetAutoStart(_autoStartItem.Checked);
            };

            // 配置管理子菜单
            ToolStripMenuItem configMenu = new ToolStripMenuItem("配置管理");

            _autoSaveItem = new ToolStripMenuItem("自动保存配置");
            _autoSaveItem.CheckOnClick = true;
            _autoSaveItem.Checked = ConfigStore.IsAutoSaveEnabled();
            _autoSaveItem.Click += delegate
            {
                Action<bool> h = AutoSaveToggled;
                if (h != null) h(_autoSaveItem.Checked);
            };

            ToolStripMenuItem saveNowItem = new ToolStripMenuItem("立即保存配置");
            saveNowItem.Click += delegate
            {
                Action h = SaveConfigNowRequested;
                if (h != null) h();
            };

            ToolStripMenuItem reloadItem = new ToolStripMenuItem("重新读取当前配置");
            reloadItem.Click += delegate
            {
                Action h = ReloadConfigRequested;
                if (h != null) h();
            };

            ToolStripMenuItem loadFromFileItem = new ToolStripMenuItem("从文件读取配置...");
            loadFromFileItem.Click += delegate
            {
                Action h = LoadConfigFromFileRequested;
                if (h != null) h();
            };

            ToolStripMenuItem saveAsItem = new ToolStripMenuItem("另存配置为...");
            saveAsItem.Click += delegate
            {
                Action h = SaveConfigAsRequested;
                if (h != null) h();
            };

            ToolStripMenuItem changePathItem = new ToolStripMenuItem("更改配置保存地址...");
            changePathItem.Click += delegate
            {
                Action h = ChangeConfigPathRequested;
                if (h != null) h();
            };

            ToolStripMenuItem openFolderItem = new ToolStripMenuItem("打开配置所在文件夹");
            openFolderItem.Click += delegate
            {
                Action h = OpenConfigFolderRequested;
                if (h != null) h();
            };

            ToolStripMenuItem resetItem = new ToolStripMenuItem("重置所有配置...");
            resetItem.Click += delegate
            {
                Action h = ResetAllConfigRequested;
                if (h != null) h();
            };

            configMenu.DropDownItems.Add(_autoSaveItem);
            configMenu.DropDownItems.Add(new ToolStripSeparator());
            configMenu.DropDownItems.Add(saveNowItem);
            configMenu.DropDownItems.Add(reloadItem);
            configMenu.DropDownItems.Add(new ToolStripSeparator());
            configMenu.DropDownItems.Add(loadFromFileItem);
            configMenu.DropDownItems.Add(saveAsItem);
            configMenu.DropDownItems.Add(changePathItem);
            configMenu.DropDownItems.Add(openFolderItem);
            configMenu.DropDownItems.Add(new ToolStripSeparator());
            configMenu.DropDownItems.Add(resetItem);

            ToolStripMenuItem exitItem = new ToolStripMenuItem("保存并退出");
            exitItem.Click += delegate
            {
                Action h = ExitRequested;
                if (h != null) h();
            };

            ToolStripMenuItem exitNoSaveItem = new ToolStripMenuItem("不保存并退出");
            exitNoSaveItem.Click += delegate
            {
                Action h = ExitWithoutSavingRequested;
                if (h != null) h();
            };

            menu.Items.Add(newItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_toggleHideItem);
            menu.Items.Add(unlockItem);
            menu.Items.Add(restoreBgItem);
            menu.Items.Add(refreshGridItem);
            menu.Items.Add(_gridOccupancyItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(configMenu);
            menu.Items.Add(_autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);
            menu.Items.Add(exitNoSaveItem);

            _notifyIcon = new NotifyIcon
            {
                Text = "桌面贴图小组件 (DesktopPinWidget)",
                Icon = CreateAppIcon(),
                ContextMenuStrip = menu,
                Visible = true
            };

            _notifyIcon.DoubleClick += delegate
            {
                Action h = ToggleAllVisibilityRequested;
                if (h != null) h();
            };
        }

        public void UpdateHiddenState(bool allHidden)
        {
            _toggleHideItem.Text = allHidden
                ? "一键显示全部贴图 (Ctrl+Alt+H)"
                : "一键隐藏全部贴图 (Ctrl+Alt+H)";
        }

        public void UpdateAutoStartState(bool enabled)
        {
            _autoStartItem.Checked = enabled;
        }

        public void UpdateAutoSaveState(bool enabled)
        {
            _autoSaveItem.Checked = enabled;
        }

        public void UpdateGridOccupancyState(bool enabled)
        {
            _gridOccupancyItem.Checked = enabled;
        }

        public void RefreshThemeIcon()
        {
            try
            {
                Icon oldIcon = _notifyIcon.Icon;
                _notifyIcon.Icon = CreateAppIcon();
                if (oldIcon != null)
                {
                    oldIcon.Dispose();
                }
            }
            catch
            {
            }
        }

        public void ShowBalloon(string title, string text)
        {
            try
            {
                _notifyIcon.ShowBalloonTip(2500, title, text, ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static bool IsLightTaskbar()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("SystemUsesLightTheme");
                        if (val != null && Convert.ToInt32(val) == 1)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath path = new GraphicsPath();
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Draws a soft, bold Win11 Fluent-style monochrome tray icon
        /// (pure white on dark taskbar, charcoal on light taskbar), tuned for crisp 16~24px clarity.
        /// </summary>
        private static Icon CreateAppIcon()
        {
            Color fg = IsLightTaskbar()
                ? Color.FromArgb(255, 28, 28, 28)
                : Color.White;

            using (Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                // Bold, softly rounded Win11 Fluent outer frame (matches Win11 battery/monitor weight)
                using (Pen framePen = new Pen(fg, 3.4f))
                using (SolidBrush fillBrush = new SolidBrush(fg))
                using (GraphicsPath outerFrame = CreateRoundedRect(2.7f, 4.7f, 26.6f, 22.6f, 6.4f))
                using (GraphicsPath innerClip = CreateRoundedRect(5.4f, 7.4f, 21.2f, 17.2f, 3.6f))
                {
                    g.DrawPath(framePen, outerFrame);

                    // Soft minimalist filled hill silhouette inside with breathing gap
                    g.SetClip(innerClip);
                    using (GraphicsPath hill = new GraphicsPath())
                    {
                        hill.AddBezier(
                            new PointF(4.0f, 25.5f),
                            new PointF(9.0f, 14.2f),
                            new PointF(14.5f, 14.2f),
                            new PointF(19.5f, 22.0f));
                        hill.AddBezier(
                            new PointF(19.5f, 22.0f),
                            new PointF(22.2f, 17.6f),
                            new PointF(25.2f, 18.2f),
                            new PointF(28.0f, 25.5f));
                        hill.AddLine(new PointF(28.0f, 26.5f), new PointF(4.0f, 26.5f));
                        hill.CloseFigure();
                        g.FillPath(fillBrush, hill);
                    }
                    g.ResetClip();

                    // Bold soft sun dot in upper-right
                    g.FillEllipse(fillBrush, 19.0f, 9.4f, 4.8f, 4.8f);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        public void Dispose()
        {
            try
            {
                Icon icon = _notifyIcon.Icon;
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                if (icon != null)
                {
                    icon.Dispose();
                }
            }
            catch
            {
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using DesktopPinWidget.Models;
using DesktopPinWidget.Native;
using DesktopPinWidget.Services;
using WinForms = System.Windows.Forms;

namespace DesktopPinWidget.UI
{
    public class PinWidgetWindow : Window
    {
        private enum ResizeDirection
        {
            None,
            Left,
            Right,
            Top,
            Bottom,
            TopLeft,
            TopRight,
            BottomLeft,
            BottomRight
        }

        private const double ResizeEdgeMargin = 10.0;
        private const double MinToolbarWidth = 175.0;
        private const double MinToolbarHeight = 100.0;

        public PinWidgetConfig Config { get; private set; }
        public bool IsInteracting { get { return _isDragging || _isResizing; } }

        public event Action<PinWidgetWindow> ConfigChanged;
        public event Action<PinWidgetWindow> DuplicateRequested;
        public event Action<PinWidgetWindow> CloseRequested;
        public event Action<bool> GridOccupancyToggleRequested;

        public Func<bool> IsGridOccupancyEnabledProvider;
        public Func<PinWidgetWindow, string, List<GridRect>> OtherGridFramesProvider;

        private readonly FolderImageProvider _imageProvider = new FolderImageProvider();
        private readonly DispatcherTimer _slideTimer = new DispatcherTimer();
        private readonly DispatcherTimer _gifTimer = new DispatcherTimer();
        private readonly GridPreviewWindow _gridPreview = new GridPreviewWindow();

        private GifAnimationData _currentGif;
        private int _gifFrameIndex;

        private readonly Grid _rootGrid;
        private readonly Grid _imageHost;
        private readonly Border _hoverFrame;
        private readonly Image _imageControl;
        private readonly Rectangle _tileLayer;
        private readonly ImageBrush _tileBrush;
        private BitmapSource _currentBitmapSource;
        private readonly Border _placeholderCard;
        private readonly TextBlock _placeholderText;
        private readonly Border _toolbarPill;
        private readonly Button _prevBtn;
        private readonly Button _nextBtn;
        private readonly Button _lockBtn;
        private readonly TextBlock _statusToast;
        private readonly DispatcherTimer _toastTimer = new DispatcherTimer();
        private static readonly Brush ActiveHitTestBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _attachedHostHwnd = IntPtr.Zero;
        private bool _suppressZOrderHook;
        private bool _isInitializing;
        private bool _contentInitialized;
        private bool _isFrameHoverActive;
        private double _currentImageAspectRatio = 1.0;
        private double _stableGridAreaPx;
        private bool _hasImage;

        // Custom drag & resize state
        private bool _isDragging;
        private bool _isResizing;
        private ResizeDirection _resizeDir = ResizeDirection.None;
        private Win32Desktop.POINT _dragStartCursorPx;
        private double _dragStartLeft;
        private double _dragStartTop;
        private double _resizeStartWidth;
        private double _resizeStartHeight;
        private GridRect _resizeStartGrid;
        private DesktopGridMetrics _dragMetrics;
        private GridRect _pendingGridRect;
        private bool _pendingGridValid = true;

        public PinWidgetWindow(PinWidgetConfig config)
        {
            Config = config;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            AllowDrop = true;
            Opacity = Config.Opacity;
            Width = 320;
            Height = 240;

            _rootGrid = new Grid
            {
                // Starts fully transparent (Alpha = 0) so empty margins don't intercept hover/clicks
                // until the cursor intentionally enters the image itself.
                Background = Brushes.Transparent
            };

            // Image host container (applies grid inner padding & clips Fill/Tile/Center modes cleanly)
            _imageHost = new Grid
            {
                Background = Brushes.Transparent,
                ClipToBounds = true
            };
            _imageHost.SizeChanged += delegate
            {
                UpdateImageCornerClip();
                UpdateImageInnerOffset();
            };

            // Image control (pure frameless with optional soft rounded corners)
            _imageControl = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(_imageControl, BitmapScalingMode.HighQuality);
            _imageControl.SizeChanged += delegate
            {
                UpdateImageCornerClip();
                UpdateImageInnerOffset();
            };
            _imageControl.MouseEnter += delegate { ActivateFrameHover(); };

            // Tile layer for ImageFitMode.Tile
            _tileBrush = new ImageBrush
            {
                TileMode = TileMode.Tile,
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewportUnits = BrushMappingMode.Absolute
            };
            _tileLayer = new Rectangle
            {
                Fill = _tileBrush,
                Visibility = Visibility.Collapsed
            };
            RenderOptions.SetBitmapScalingMode(_tileLayer, BitmapScalingMode.HighQuality);
            _tileLayer.MouseEnter += delegate { ActivateFrameHover(); };

            _imageHost.Children.Add(_imageControl);
            _imageHost.Children.Add(_tileLayer);

            // Hover frame border (only visible when mouse hovers)
            _hoverFrame = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(4),
                IsHitTestVisible = false,
                Opacity = 0
            };

            // Empty / folder-not-selected placeholder
            _placeholderText = new TextBlock
            {
                Text = "选择图片文件夹或单张图片\n也可直接拖入图片或目录",
                Foreground = new SolidColorBrush(Color.FromRgb(230, 235, 245)),
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            };

            Button pickFolderBtn = new Button
            {
                Content = "选择文件夹",
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(56, 139, 253)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            pickFolderBtn.Click += delegate { PromptSelectFolder(); };

            Button pickImageBtn = new Button
            {
                Content = "选择单张图片",
                Padding = new Thickness(12, 6, 12, 6),
                Background = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            pickImageBtn.Click += delegate { PromptSelectSingleImage(); };

            StackPanel btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            btnRow.Children.Add(pickFolderBtn);
            btnRow.Children.Add(pickImageBtn);

            StackPanel placeholderStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            placeholderStack.Children.Add(_placeholderText);
            placeholderStack.Children.Add(btnRow);

            _placeholderCard = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(215, 28, 33, 43)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, 120, 140, 170)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18),
                Visibility = Visibility.Collapsed,
                Child = placeholderStack
            };
            _placeholderCard.MouseEnter += delegate { ActivateFrameHover(); };

            // Floating hover toolbar (compact 5-icon pill; Play/Pause and Placement Mode are in right-click menu)
            StackPanel toolbarPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            _prevBtn = CreateToolbarButton("◀", "上一张", delegate { ShowPreviousImage(true); });
            _nextBtn = CreateToolbarButton("▶", "下一张", delegate { ShowNextImage(true); });
            Button openBtn = CreateToolbarButton("↗", "打开当前图片", delegate { OpenCurrentImage(); });
            _lockBtn = CreateToolbarButton("🔓", "锁定位置与大小", delegate { ToggleLock(); });
            Button menuBtn = CreateToolbarButton("⚙", "更多设置（右键菜单）", delegate { OpenContextMenu(); });

            toolbarPanel.Children.Add(_prevBtn);
            toolbarPanel.Children.Add(_nextBtn);
            toolbarPanel.Children.Add(openBtn);
            toolbarPanel.Children.Add(_lockBtn);
            toolbarPanel.Children.Add(menuBtn);

            Viewbox toolbarScaler = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = toolbarPanel
            };

            _toolbarPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(195, 20, 24, 32)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(5, 3, 5, 3),
                Margin = new Thickness(6, 0, 6, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Opacity = 0,
                Child = toolbarScaler
            };

            // Subtle toast message (top-center)
            _statusToast = new TextBlock
            {
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(190, 20, 24, 32)),
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };

            _rootGrid.Children.Add(_imageHost);
            _rootGrid.Children.Add(_placeholderCard);
            _rootGrid.Children.Add(_hoverFrame);
            _rootGrid.Children.Add(_toolbarPill);
            _rootGrid.Children.Add(_statusToast);
            Content = _rootGrid;

            // Timers
            _slideTimer.Tick += delegate
            {
                if (!IsSingleImageMode && !Config.IsPaused && !IsInteracting && Config.IntervalSeconds > 0 && _imageProvider.ActiveCount > 1)
                {
                    ShowNextImage();
                }
            };

            _toastTimer.Interval = TimeSpan.FromSeconds(1.8);
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                _statusToast.Visibility = Visibility.Collapsed;
            };

            _gifTimer.Tick += delegate
            {
                if (_currentGif == null || _currentGif.Frames.Count <= 1)
                {
                    _gifTimer.Stop();
                    return;
                }
                if (!IsVisible)
                {
                    return;
                }
                _gifFrameIndex = (_gifFrameIndex + 1) % _currentGif.Frames.Count;
                SetDisplayedBitmapSource(_currentGif.Frames[_gifFrameIndex]);
                _gifTimer.Interval = TimeSpan.FromMilliseconds(_currentGif.DelaysMs[_gifFrameIndex]);
            };

            _imageProvider.FilesChanged += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (IsSingleImageMode) return;
                    if (Config.IsPaused && _hasImage && File.Exists(GetCurrentDisplayedFilePath()))
                    {
                        return;
                    }

                    SyncAspectRatioFilter(false);
                    if (_imageProvider.TotalCount == 0)
                    {
                        ShowPlaceholder("当前文件夹内暂无图片\n放入图片后将自动加载");
                    }
                    else if (_imageProvider.ActiveCount == 0)
                    {
                        ShowPlaceholder("暂无与图框近似比例的图片\n可调整图框比例或右键关闭筛选");
                    }
                    else if (!_hasImage)
                    {
                        ShowNextImage();
                    }
                }));
            };

            // Window lifecycle & input events
            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closed += OnClosed;
            SizeChanged += delegate { UpdateToolbarVisibilityForSize(); };

            MouseLeave += delegate
            {
                if (!_isDragging && !_isResizing)
                {
                    DeactivateFrameHover();
                }
            };
            MouseLeftButtonDown += OnMouseLeftButtonDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseLeftButtonUp;
            LostMouseCapture += OnLostMouseCapture;
            MouseRightButtonUp += delegate { OpenContextMenu(); };
            MouseWheel += OnMouseWheel;
            Drop += OnFileOrFolderDrop;
        }

        private bool IsSingleImageMode
        {
            get { return !string.IsNullOrEmpty(Config.SingleImagePath); }
        }

        private bool IsStaticSingleDisplay
        {
            get { return IsSingleImageMode || Config.IsPaused; }
        }

        private string GetCurrentDisplayedFilePath()
        {
            if (IsSingleImageMode) return Config.SingleImagePath;
            if (Config.IsPaused && !string.IsNullOrEmpty(Config.PausedImagePath)) return Config.PausedImagePath;
            return _imageProvider.CurrentFile;
        }

        private void OnFileOrFolderDrop(object sender, DragEventArgs e)
        {
            if (Config.IsLocked || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;

            string first = paths[0];
            if (Directory.Exists(first))
            {
                ApplyFolderSelection(first);
            }
            else if (File.Exists(first))
            {
                ApplySingleImageSelection(first);
            }
        }

        private Button CreateToolbarButton(string text, string tooltip, Action onClick)
        {
            Button btn = new Button
            {
                Content = text,
                ToolTip = tooltip,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Padding = new Thickness(6, 2, 6, 2),
                Cursor = Cursors.Hand
            };
            btn.Click += delegate(object s, RoutedEventArgs e)
            {
                e.Handled = true;
                onClick();
            };
            return btn;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Desktop.ApplyToolWindowStyle(_hwnd);

            HwndSource source = HwndSource.FromHwnd(_hwnd);
            if (source != null)
            {
                source.AddHook(WndProc);
            }

            ApplyPlacementAndLayer();
            Win32Desktop.SetClickThrough(_hwnd, Config.IsClickThrough);
            InitializeWidgetContent();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            InitializeWidgetContent();
        }

        private void InitializeWidgetContent()
        {
            if (_contentInitialized) return;
            _contentInitialized = true;

            _isInitializing = true;
            try
            {
                UpdateToolbarVisuals();
                ApplyGeometryForCurrentState();

                if (IsSingleImageMode)
                {
                    if (!File.Exists(Config.SingleImagePath) || !LoadImageFile(Config.SingleImagePath))
                    {
                        ShowPlaceholder("原图片已移动、删除或无法解码\n请重新选择图片或文件夹");
                    }
                }
                else if (!string.IsNullOrEmpty(Config.FolderPath) && Directory.Exists(Config.FolderPath))
                {
                    _imageProvider.SetFolder(Config.FolderPath, Config.IncludeSubfolders);
                    if (_imageProvider.TotalCount == 0)
                    {
                        ShowPlaceholder("文件夹内暂无图片\n支持 PNG/JPG/WebP/GIF/BMP");
                    }
                    else if (Config.IsPaused)
                    {
                        string pausedTarget = !string.IsNullOrEmpty(Config.PausedImagePath) && File.Exists(Config.PausedImagePath)
                            ? Config.PausedImagePath
                            : Config.LastImagePath;

                        if (!string.IsNullOrEmpty(pausedTarget) && File.Exists(pausedTarget) && LoadImageFile(pausedTarget))
                        {
                            _imageProvider.JumpToFile(pausedTarget);
                        }
                        else
                        {
                            ShowNextImage();
                        }

                        if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio)
                        {
                            SyncAspectRatioFilter(false);
                        }
                    }
                    else if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio)
                    {
                        // Display a matching image immediately without ever flashing the placeholder card,
                        // while the full folder aspect-ratio pool builds in the background.
                        double targetRatio = GetCurrentFrameAspectRatio();
                        string quickPick = _imageProvider.PickQuickInitialImage(true, targetRatio, Config.LastImagePath);
                        if (string.IsNullOrEmpty(quickPick) || !LoadImageFile(quickPick))
                        {
                            if (!string.IsNullOrEmpty(Config.LastImagePath) && File.Exists(Config.LastImagePath))
                            {
                                _imageProvider.JumpToFile(Config.LastImagePath);
                                LoadImageFile(Config.LastImagePath);
                            }
                        }
                        SyncAspectRatioFilter(true);
                    }
                    else
                    {
                        SyncAspectRatioFilter(false);
                        ShowNextImage();
                    }
                }
                else if (!string.IsNullOrEmpty(Config.FolderPath) && !Directory.Exists(Config.FolderPath))
                {
                    ShowPlaceholder("原文件夹已移动或不存在\n请重新选择文件夹或图片");
                }
                else
                {
                    ShowPlaceholder("选择图片文件夹或单张图片\n也可直接拖入图片或目录");
                }

                RestartSlideTimer();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _slideTimer.Stop();
            _toastTimer.Stop();
            StopGifAnimation();
            _imageProvider.Dispose();
            try { _gridPreview.Close(); } catch { }
            if (_attachedHostHwnd != IntPtr.Zero)
            {
                Win32Desktop.RedrawDesktopHost(_attachedHostHwnd);
            }
        }

        private void StopGifAnimation()
        {
            _gifTimer.Stop();
            _currentGif = null;
            _gifFrameIndex = 0;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32Desktop.WM_WINDOWPOSCHANGING && !_suppressZOrderHook)
            {
                bool keepOnDesktopLayer =
                    Config.PlacementMode == PlacementMode.DesktopIconGrid ||
                    (Config.PlacementMode == PlacementMode.Free && Config.LayerMode == LayerMode.DesktopBottom);

                if (keepOnDesktopLayer)
                {
                    Win32Desktop.WINDOWPOS pos = (Win32Desktop.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Win32Desktop.WINDOWPOS));
                    // Fast path: pure move/resize without Z-order change needs no Z-order adjustment
                    if ((pos.flags & Win32Desktop.SWP_NOZORDER) != 0)
                    {
                        return IntPtr.Zero;
                    }
                    IntPtr insertAfter = Win32Desktop.GetInsertAfterJustAboveDesktop(hwnd);
                    if (insertAfter != IntPtr.Zero)
                    {
                        pos.hwndInsertAfter = insertAfter;
                        pos.flags &= ~Win32Desktop.SWP_NOZORDER;
                    }
                    else
                    {
                        pos.flags |= Win32Desktop.SWP_NOZORDER;
                    }
                    Marshal.StructureToPtr(pos, lParam, true);
                }
            }
            return IntPtr.Zero;
        }

        public void RefreshDesktopAttachment()
        {
            if (_hwnd == IntPtr.Zero || IsInteracting) return;
            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                if (_attachedHostHwnd != IntPtr.Zero)
                {
                    Win32Desktop.DetachFromDesktopIconLayer(_hwnd);
                    _attachedHostHwnd = IntPtr.Zero;
                }
                Topmost = false;
                Win32Desktop.SendToDesktopLayer(_hwnd);
                ApplyGeometryForCurrentState();
            }
            else if (Config.LayerMode == LayerMode.WallpaperBackground)
            {
                _attachedHostHwnd = Win32Desktop.AttachToWallpaperLayer(_hwnd);
                ApplyGeometryForCurrentState();
            }
            else if (Config.LayerMode == LayerMode.DesktopBottom)
            {
                Win32Desktop.SendToDesktopLayer(_hwnd);
            }
        }

        public void RestoreFromWallpaperLayer()
        {
            if (Config.PlacementMode == PlacementMode.Free && Config.LayerMode == LayerMode.WallpaperBackground)
            {
                Config.LayerMode = LayerMode.DesktopBottom;
                ApplyPlacementAndLayer();
                ApplyGeometryForCurrentState();
                ShowToast("已从背景图层切回桌面层");
                NotifyConfigChanged();
            }
        }

        public void RefreshGridMetrics()
        {
            if (IsInteracting) return;
            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                ApplyGeometryForCurrentState();
            }
        }

        public void SetClickThroughState(bool enabled)
        {
            Config.IsClickThrough = enabled;
            if (_hwnd != IntPtr.Zero)
            {
                Win32Desktop.SetClickThrough(_hwnd, enabled);
            }
            if (enabled)
            {
                DeactivateFrameHover();
            }
            NotifyConfigChanged();
        }

        public void SetLockedState(bool locked)
        {
            Config.IsLocked = locked;
            UpdateToolbarVisuals();
            NotifyConfigChanged();
        }

        private void ApplyPlacementAndLayer()
        {
            if (_hwnd == IntPtr.Zero) return;

            _suppressZOrderHook = true;
            try
            {
                if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
                {
                    if (_attachedHostHwnd != IntPtr.Zero)
                    {
                        Win32Desktop.DetachFromDesktopIconLayer(_hwnd);
                        _attachedHostHwnd = IntPtr.Zero;
                    }
                    Topmost = false;
                    Win32Desktop.SendToDesktopLayer(_hwnd);
                    Visibility = Visibility.Visible;
                    InvalidateVisual();
                }
                else if (Config.LayerMode == LayerMode.WallpaperBackground)
                {
                    Topmost = false;
                    DeactivateFrameHover();
                    _attachedHostHwnd = Win32Desktop.AttachToWallpaperLayer(_hwnd);
                }
                else
                {
                    if (_attachedHostHwnd != IntPtr.Zero)
                    {
                        Win32Desktop.DetachFromDesktopIconLayer(_hwnd);
                        _attachedHostHwnd = IntPtr.Zero;
                    }

                    if (Config.LayerMode == LayerMode.AlwaysOnTop)
                    {
                        Topmost = true;
                    }
                    else
                    {
                        Topmost = false;
                        Win32Desktop.SendToDesktopLayer(_hwnd);
                    }

                    Visibility = Visibility.Visible;
                    InvalidateVisual();
                }
            }
            finally
            {
                _suppressZOrderHook = false;
            }

            UpdateToolbarVisuals();
        }

        private void GetDesktopHostOffsetDip(out double offsetX, out double offsetY)
        {
            offsetX = 0;
            offsetY = 0;
            if (_attachedHostHwnd == IntPtr.Zero) return;

            double dpiX, dpiY;
            Win32Desktop.GetDpiScale(this, out dpiX, out dpiY);
            Win32Desktop.POINT pt = Win32Desktop.GetDesktopHostOffsetPx(_attachedHostHwnd);
            offsetX = pt.X / dpiX;
            offsetY = pt.Y / dpiY;
        }

        private bool IsGridOccupancyEnabled()
        {
            Func<bool> provider = IsGridOccupancyEnabledProvider;
            return provider == null || provider();
        }

        private DesktopGridMetrics GetGridMetricsForWidget(string overrideMonitorDeviceName = null)
        {
            string targetMonitor = !string.IsNullOrEmpty(overrideMonitorDeviceName)
                ? overrideMonitorDeviceName
                : Config.MonitorDeviceName;

            bool occupancyEnabled = IsGridOccupancyEnabled();
            DesktopGridMetrics metrics = Win32Desktop.GetDesktopGridMetrics(
                this,
                targetMonitor,
                occupancyEnabled && Config.AvoidDesktopIcons);

            if (occupancyEnabled && OtherGridFramesProvider != null)
            {
                List<GridRect> others = OtherGridFramesProvider(this, metrics.MonitorDeviceName);
                if (others != null)
                {
                    foreach (GridRect other in others)
                    {
                        for (int c = other.Col; c < other.Col + other.Cols; c++)
                        {
                            for (int r = other.Row; r < other.Row + other.Rows; r++)
                            {
                                if (c >= 0 && r >= 0 && c < metrics.MaxCols && r < metrics.MaxRows)
                                {
                                    metrics.OccupiedCells.Add(DesktopGridMetrics.PackCell(c, r));
                                }
                            }
                        }
                    }
                }
            }

            return metrics;
        }

        private void CaptureStableGridArea(DesktopGridMetrics metrics)
        {
            if (metrics == null) return;
            _stableGridAreaPx = Math.Max(1, Config.GridCols) * metrics.CellWidth *
                                Math.Max(1, Config.GridRows) * metrics.CellHeight;
        }

        private void ApplyGridVisualPositionOnly()
        {
            if (Config.PlacementMode != PlacementMode.DesktopIconGrid) return;
            _imageHost.Margin = new Thickness(Math.Max(0, Config.GridIconSpacing));

            DesktopGridMetrics metrics = GetGridMetricsForWidget();
            GridRect current = GridSnapService.ClampGridRect(new GridRect
            {
                Col = Config.GridCol,
                Row = Config.GridRow,
                Cols = Config.GridCols,
                Rows = Config.GridRows
            }, metrics);

            Rect screenRect = GridSnapService.GridToScreenRect(current, metrics);
            double hostOffX, hostOffY;
            GetDesktopHostOffsetDip(out hostOffX, out hostOffY);

            Width = screenRect.Width;
            Height = screenRect.Height;
            Left = screenRect.Left - hostOffX;
            Top = screenRect.Top - hostOffY;
            UpdateImageInnerOffset();
        }

        private void PushOverlappingIconsIfEnabled(DesktopGridMetrics metrics)
        {
            if (IsGridOccupancyEnabled() && Config.PlacementMode == PlacementMode.DesktopIconGrid && !Config.AvoidDesktopIcons)
            {
                Win32Desktop.MoveOverlappingDesktopIcons(
                    Config.GridCol, Config.GridRow, Config.GridCols, Config.GridRows, metrics);
            }
        }

        private void ApplyGeometryForCurrentState(bool isSlideshowImageChange = false)
        {
            double aspect = _hasImage ? _currentImageAspectRatio : (4.0 / 3.0);
            if (aspect <= 0.05 || double.IsNaN(aspect) || double.IsInfinity(aspect)) aspect = 1.0;

            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                _imageHost.Margin = new Thickness(Math.Max(0, Config.GridIconSpacing));

                DesktopGridMetrics metrics = GetGridMetricsForWidget();
                if (_stableGridAreaPx <= 100)
                {
                    CaptureStableGridArea(metrics);
                }

                GridRect current = new GridRect
                {
                    Col = Config.GridCol,
                    Row = Config.GridRow,
                    Cols = Config.GridCols,
                    Rows = Config.GridRows
                };

                bool useFixedGrid = Config.FixedFrameSize || Config.GridResizeStrategy == GridResizeStrategy.FixedGrid;
                GridRect target;

                if (isSlideshowImageChange && useFixedGrid)
                {
                    // Never jump or shrink a fixed grid frame during automatic/manual image switches
                    target = GridSnapService.ClampGridRect(current, metrics);
                }
                else if (!useFixedGrid && _hasImage)
                {
                    target = GridSnapService.ComputeAutoAdaptedGrid(current, aspect, metrics, _stableGridAreaPx);
                }
                else
                {
                    target = GridSnapService.FindBestFreeSlotWithShrink(current, metrics);
                }

                Config.GridCol = target.Col;
                Config.GridRow = target.Row;
                Config.GridCols = target.Cols;
                Config.GridRows = target.Rows;

                Rect screenRect = GridSnapService.GridToScreenRect(target, metrics);
                double hostOffX, hostOffY;
                GetDesktopHostOffsetDip(out hostOffX, out hostOffY);

                Width = screenRect.Width;
                Height = screenRect.Height;
                Left = screenRect.Left - hostOffX;
                Top = screenRect.Top - hostOffY;
                UpdateImageInnerOffset();

                if (!isSlideshowImageChange)
                {
                    PushOverlappingIconsIfEnabled(metrics);
                }
            }
            else
            {
                _imageHost.Margin = new Thickness(0);
                _imageControl.RenderTransform = null;
                if (isSlideshowImageChange && Config.FixedFrameSize)
                {
                    // Fixed free-mode frame keeps its exact position and size across image switches
                    return;
                }

                double refCenterX = Config.Left + ((Config.FixedFrameSize ? Config.FixedWidth : Width) / 2.0);
                double refCenterY = Config.Top + ((Config.FixedFrameSize ? Config.FixedHeight : Height) / 2.0);
                Rect workArea = Win32Desktop.GetWorkAreaDipForPoint(this, refCenterX, refCenterY);
                double newW, newH, newLeft, newTop;

                if (Config.FixedFrameSize)
                {
                    newW = Math.Max(80, Math.Min(2000, Config.FixedWidth));
                    newH = Math.Max(80, Math.Min(2000, Config.FixedHeight));
                    newLeft = Config.Left;
                    newTop = Config.Top;
                }
                else
                {
                    double oldCenterX = Config.Left + (Width / 2.0);
                    double oldCenterY = Config.Top + (Height / 2.0);

                    if (aspect >= 1.0)
                    {
                        newW = Config.BaseLongEdge;
                        newH = Math.Max(60, Config.BaseLongEdge / aspect);
                    }
                    else
                    {
                        newH = Config.BaseLongEdge;
                        newW = Math.Max(60, Config.BaseLongEdge * aspect);
                    }

                    newLeft = oldCenterX - (newW / 2.0);
                    newTop = oldCenterY - (newH / 2.0);
                }

                // Keep widget inside screen bounds
                if (newLeft < workArea.Left) newLeft = workArea.Left;
                if (newTop < workArea.Top) newTop = workArea.Top;
                if (newLeft + newW > workArea.Right) newLeft = Math.Max(workArea.Left, workArea.Right - newW);
                if (newTop + newH > workArea.Bottom) newTop = Math.Max(workArea.Top, workArea.Bottom - newH);

                double hostOffX, hostOffY;
                GetDesktopHostOffsetDip(out hostOffX, out hostOffY);

                Width = newW;
                Height = newH;
                Left = newLeft - hostOffX;
                Top = newTop - hostOffY;

                Config.Left = newLeft;
                Config.Top = newTop;
            }
        }

        private void ShowNextImage(bool resetSlideTimer = false)
        {
            const int maxAttempts = 12;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                string file = _imageProvider.NextRandom();
                if (string.IsNullOrEmpty(file))
                {
                    break;
                }
                if (LoadImageFile(file))
                {
                    if (resetSlideTimer) RestartSlideTimer();
                    return;
                }
            }

            if (!_hasImage)
            {
                if (_imageProvider.TotalCount == 0)
                {
                    ShowPlaceholder("当前文件夹内暂无图片\n支持 PNG/JPG/WebP/GIF/BMP");
                }
                else if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio && !_imageProvider.IsFiltering && _imageProvider.ActiveCount == 0)
                {
                    ShowPlaceholder("暂无与图框近似比例的图片\n可调整图框比例或右键关闭筛选");
                }
                else if (!_imageProvider.IsFiltering)
                {
                    ShowPlaceholder("当前文件夹内的图片无法解码\n请尝试 PNG/JPG/GIF/BMP 格式");
                }
            }
        }

        private void ShowPreviousImage(bool resetSlideTimer = false)
        {
            string file = _imageProvider.Previous();
            if (!string.IsNullOrEmpty(file) && LoadImageFile(file))
            {
                if (resetSlideTimer) RestartSlideTimer();
            }
        }

        private bool LoadImageFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                string ext = Path.GetExtension(filePath);
                if (string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase))
                {
                    GifAnimationData gif = GifAnimationData.TryLoad(filePath);
                    if (gif != null && gif.Frames.Count > 1)
                    {
                        StopGifAnimation();
                        _currentGif = gif;
                        _gifFrameIndex = 0;
                        _hasImage = true;
                        _currentImageAspectRatio = (gif.PixelHeight > 0) ? ((double)gif.PixelWidth / gif.PixelHeight) : 1.0;
                        _placeholderCard.Visibility = Visibility.Collapsed;
                        _imageHost.Visibility = Visibility.Visible;

                        ApplyGeometryForCurrentState(true);
                        PresentFrameWithOptionalFade(gif.Frames[0]);

                        _gifTimer.Interval = TimeSpan.FromMilliseconds(gif.DelaysMs[0]);
                        _gifTimer.Start();

                        Config.LastImagePath = filePath;
                        if (Config.IsPaused && !IsSingleImageMode)
                        {
                            Config.PausedImagePath = filePath;
                        }
                        NotifyConfigChanged();
                        return true;
                    }
                }

                BitmapSource bmp = DecodeStaticBitmapOptimized(filePath, ext);
                if (bmp == null) return false;

                StopGifAnimation();
                _hasImage = true;
                _currentImageAspectRatio = (bmp.PixelHeight > 0) ? ((double)bmp.PixelWidth / bmp.PixelHeight) : 1.0;
                _placeholderCard.Visibility = Visibility.Collapsed;
                _imageHost.Visibility = Visibility.Visible;

                ApplyGeometryForCurrentState(true);
                PresentFrameWithOptionalFade(bmp);

                Config.LastImagePath = filePath;
                if (Config.IsPaused && !IsSingleImageMode)
                {
                    Config.PausedImagePath = filePath;
                }
                NotifyConfigChanged();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private BitmapSource DecodeStaticBitmapOptimized(string filePath, string ext)
        {
            const int MaxDecodedLongEdge = 2560;
            bool allowDownscale = (Config.ImageFitMode != ImageFitMode.Center && Config.ImageFitMode != ImageFitMode.Tile);
            bool isJpeg = string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase);

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int rawW = 0;
                int rawH = 0;
                double rotateAngle = 0.0;

                try
                {
                    BitmapDecoder dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (dec.Frames.Count > 0)
                    {
                        BitmapFrame frame0 = dec.Frames[0];
                        rawW = frame0.PixelWidth;
                        rawH = frame0.PixelHeight;

                        if (isJpeg)
                        {
                            BitmapMetadata meta = frame0.Metadata as BitmapMetadata;
                            if (meta != null && meta.ContainsQuery("/app1/ifd/{ushort=274}"))
                            {
                                object val = meta.GetQuery("/app1/ifd/{ushort=274}");
                                if (val != null)
                                {
                                    ushort orient = Convert.ToUInt16(val);
                                    if (orient == 6) rotateAngle = 90.0;
                                    else if (orient == 3) rotateAngle = 180.0;
                                    else if (orient == 8) rotateAngle = 270.0;
                                }
                            }
                        }
                    }
                }
                catch
                {
                }

                fs.Position = 0;

                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;

                if (allowDownscale && (rawW > MaxDecodedLongEdge || rawH > MaxDecodedLongEdge))
                {
                    if (rawW >= rawH)
                    {
                        bmp.DecodePixelWidth = MaxDecodedLongEdge;
                    }
                    else
                    {
                        bmp.DecodePixelHeight = MaxDecodedLongEdge;
                    }
                }

                bmp.EndInit();
                bmp.Freeze();

                if (rotateAngle > 0.1)
                {
                    TransformedBitmap rotated = new TransformedBitmap(bmp, new RotateTransform(rotateAngle));
                    rotated.Freeze();
                    return rotated;
                }

                return bmp;
            }
        }

        private bool UsesBrushLayer()
        {
            return Config.ImageFitMode == ImageFitMode.Fill || Config.ImageFitMode == ImageFitMode.Tile;
        }

        private void SetDisplayedBitmapSource(BitmapSource source)
        {
            _currentBitmapSource = source;
            if (UsesBrushLayer())
            {
                _tileBrush.ImageSource = source;
                if (Config.ImageFitMode == ImageFitMode.Tile)
                {
                    if (source != null)
                    {
                        double tw = Math.Max(1.0, source.Width);
                        double th = Math.Max(1.0, source.Height);
                        _tileBrush.Viewport = new Rect(0, 0, tw, th);
                    }
                }
                else
                {
                    UpdateFillBrushViewbox();
                }
            }
            else
            {
                _imageControl.Source = source;
            }
        }

        private void UpdateFillBrushViewbox()
        {
            if (Config.ImageFitMode != ImageFitMode.Fill || _currentBitmapSource == null) return;

            double hostW = _imageHost.ActualWidth > 1 ? _imageHost.ActualWidth : Width;
            double hostH = _imageHost.ActualHeight > 1 ? _imageHost.ActualHeight : Height;
            double imgW = _currentBitmapSource.PixelWidth;
            double imgH = _currentBitmapSource.PixelHeight;
            if (hostW <= 1 || hostH <= 1 || imgW <= 1 || imgH <= 1)
            {
                _tileBrush.Viewbox = new Rect(0, 0, 1, 1);
                return;
            }

            double imgAspect = imgW / imgH;
            double hostAspect = hostW / hostH;

            double vw, vh, vx, vy;
            if (imgAspect > hostAspect)
            {
                // Wider than frame: show full height (100%) and maximum centered width
                vw = Math.Max(0.01, Math.Min(1.0, hostAspect / imgAspect));
                vh = 1.0;
                vx = (1.0 - vw) / 2.0;
                vy = 0.0;

                if (Config.PlacementMode == PlacementMode.DesktopIconGrid && Config.GridEdgeOffsetX != 0)
                {
                    double scaledImgW = hostH * imgAspect;
                    if (scaledImgW > 1)
                    {
                        vx -= Config.GridEdgeOffsetX / scaledImgW;
                    }
                }
                vx = Math.Max(0.0, Math.Min(1.0 - vw, vx));
            }
            else
            {
                // Taller than frame: show full width (100%) and maximum centered height
                vw = 1.0;
                vh = Math.Max(0.01, Math.Min(1.0, imgAspect / hostAspect));
                vx = 0.0;
                vy = (1.0 - vh) / 2.0;

                if (Config.PlacementMode == PlacementMode.DesktopIconGrid && Config.GridEdgeOffsetY != 0)
                {
                    double scaledImgH = hostW / imgAspect;
                    if (scaledImgH > 1)
                    {
                        vy -= Config.GridEdgeOffsetY / scaledImgH;
                    }
                }
                vy = Math.Max(0.0, Math.Min(1.0 - vh, vy));
            }

            _tileBrush.Viewbox = new Rect(vx, vy, vw, vh);
        }

        private void ApplyImageFitMode()
        {
            switch (Config.ImageFitMode)
            {
                case ImageFitMode.Fill:
                    _imageControl.Visibility = Visibility.Collapsed;
                    _tileLayer.Visibility = Visibility.Visible;
                    _tileBrush.TileMode = TileMode.None;
                    _tileBrush.Stretch = Stretch.Fill;
                    _tileBrush.AlignmentX = AlignmentX.Center;
                    _tileBrush.AlignmentY = AlignmentY.Center;
                    _tileBrush.ViewportUnits = BrushMappingMode.RelativeToBoundingBox;
                    _tileBrush.Viewport = new Rect(0, 0, 1, 1);
                    _tileBrush.ViewboxUnits = BrushMappingMode.RelativeToBoundingBox;
                    break;
                case ImageFitMode.Stretch:
                    _tileLayer.Visibility = Visibility.Collapsed;
                    _imageControl.Visibility = Visibility.Visible;
                    _imageControl.Stretch = Stretch.Fill;
                    _imageControl.HorizontalAlignment = HorizontalAlignment.Stretch;
                    _imageControl.VerticalAlignment = VerticalAlignment.Stretch;
                    break;
                case ImageFitMode.Center:
                    _tileLayer.Visibility = Visibility.Collapsed;
                    _imageControl.Visibility = Visibility.Visible;
                    _imageControl.Stretch = Stretch.None;
                    _imageControl.HorizontalAlignment = HorizontalAlignment.Center;
                    _imageControl.VerticalAlignment = VerticalAlignment.Center;
                    break;
                case ImageFitMode.Tile:
                    _imageControl.Visibility = Visibility.Collapsed;
                    _tileLayer.Visibility = Visibility.Visible;
                    _tileBrush.TileMode = TileMode.Tile;
                    _tileBrush.Stretch = Stretch.None;
                    _tileBrush.AlignmentX = AlignmentX.Left;
                    _tileBrush.AlignmentY = AlignmentY.Top;
                    _tileBrush.ViewportUnits = BrushMappingMode.Absolute;
                    _tileBrush.ViewboxUnits = BrushMappingMode.RelativeToBoundingBox;
                    _tileBrush.Viewbox = new Rect(0, 0, 1, 1);
                    break;
                default: // ImageFitMode.Fit
                    _tileLayer.Visibility = Visibility.Collapsed;
                    _imageControl.Visibility = Visibility.Visible;
                    _imageControl.Stretch = Stretch.Uniform;
                    _imageControl.HorizontalAlignment = HorizontalAlignment.Center;
                    _imageControl.VerticalAlignment = VerticalAlignment.Center;
                    break;
            }

            if (_currentBitmapSource != null)
            {
                SetDisplayedBitmapSource(_currentBitmapSource);
            }

            Dispatcher.BeginInvoke(new Action(delegate
            {
                UpdateImageCornerClip();
                UpdateImageInnerOffset();
            }), DispatcherPriority.Loaded);
        }

        private void PresentFrameWithOptionalFade(BitmapSource source)
        {
            ApplyImageFitMode();
            SetDisplayedBitmapSource(source);

            UIElement activeVisual = UsesBrushLayer() ? (UIElement)_tileLayer : (UIElement)_imageControl;
            if (Config.EnableFadeTransition)
            {
                activeVisual.Opacity = 0.0;
                DoubleAnimation fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260));
                activeVisual.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            }
            else
            {
                activeVisual.BeginAnimation(UIElement.OpacityProperty, null);
                activeVisual.Opacity = 1.0;
            }

            Dispatcher.BeginInvoke(new Action(delegate
            {
                UpdateImageCornerClip();
                UpdateImageInnerOffset();
            }), DispatcherPriority.Loaded);
        }

        private void UpdateImageInnerOffset()
        {
            if (Config.ImageFitMode == ImageFitMode.Fill)
            {
                _imageControl.RenderTransform = null;
                UpdateFillBrushViewbox();
                return;
            }

            if (Config.PlacementMode != PlacementMode.DesktopIconGrid || !_hasImage ||
                Config.ImageFitMode == ImageFitMode.Stretch ||
                Config.ImageFitMode == ImageFitMode.Tile)
            {
                _imageControl.RenderTransform = null;
                return;
            }

            double hostW = _imageHost.ActualWidth > 1 ? _imageHost.ActualWidth : Width;
            double hostH = _imageHost.ActualHeight > 1 ? _imageHost.ActualHeight : Height;
            double imgW = _imageControl.ActualWidth;
            double imgH = _imageControl.ActualHeight;
            if (imgW <= 1 || imgH <= 1 || hostW <= 1 || hostH <= 1)
            {
                _imageControl.RenderTransform = null;
                return;
            }

            // Strictly clamp inner image translation so the image never overflows outside the grid frame
            double maxShiftX = Math.Max(0.0, (hostW - imgW) / 2.0);
            double maxShiftY = Math.Max(0.0, (hostH - imgH) / 2.0);
            double shiftX = Math.Max(-maxShiftX, Math.Min(maxShiftX, Config.GridEdgeOffsetX));
            double shiftY = Math.Max(-maxShiftY, Math.Min(maxShiftY, Config.GridEdgeOffsetY));

            if (Math.Abs(shiftX) < 0.1 && Math.Abs(shiftY) < 0.1)
            {
                _imageControl.RenderTransform = null;
            }
            else
            {
                _imageControl.RenderTransform = new TranslateTransform(shiftX, shiftY);
            }
        }

        private void UpdateImageCornerClip()
        {
            double r = Math.Max(0, Config.CornerRadius);
            _hoverFrame.CornerRadius = new CornerRadius(r > 0 ? Math.Min(r, 24) : 4);

            if (r <= 0.1)
            {
                _imageHost.Clip = null;
                _imageControl.Clip = null;
                return;
            }

            if (Config.ImageFitMode == ImageFitMode.Fit)
            {
                _imageHost.Clip = null;
                double w = _imageControl.ActualWidth;
                double h = _imageControl.ActualHeight;
                if (w <= 1 || h <= 1)
                {
                    _imageControl.Clip = null;
                    return;
                }
                double effectiveR = Math.Min(r, Math.Min(w, h) / 2.0);
                RectangleGeometry clip = new RectangleGeometry(new Rect(0, 0, w, h), effectiveR, effectiveR);
                clip.Freeze();
                _imageControl.Clip = clip;
            }
            else
            {
                double hostW = _imageHost.ActualWidth;
                double hostH = _imageHost.ActualHeight;
                if (hostW > 1 && hostH > 1)
                {
                    double hostR = Math.Min(r, Math.Min(hostW, hostH) / 2.0);
                    RectangleGeometry hostClip = new RectangleGeometry(new Rect(0, 0, hostW, hostH), hostR, hostR);
                    hostClip.Freeze();
                    _imageHost.Clip = hostClip;
                }
                else
                {
                    _imageHost.Clip = null;
                }

                if (Config.ImageFitMode == ImageFitMode.Center)
                {
                    double imgW = _imageControl.ActualWidth;
                    double imgH = _imageControl.ActualHeight;
                    if (imgW > 1 && imgH > 1 && (imgW < hostW - 1 || imgH < hostH - 1))
                    {
                        double imgR = Math.Min(r, Math.Min(imgW, imgH) / 2.0);
                        RectangleGeometry imgClip = new RectangleGeometry(new Rect(0, 0, imgW, imgH), imgR, imgR);
                        imgClip.Freeze();
                        _imageControl.Clip = imgClip;
                    }
                    else
                    {
                        _imageControl.Clip = null;
                    }
                }
                else
                {
                    _imageControl.Clip = null;
                }
            }
        }

        private void ShowPlaceholder(string text)
        {
            StopGifAnimation();
            _hasImage = false;
            _currentBitmapSource = null;
            _imageControl.Source = null;
            _tileBrush.ImageSource = null;
            _imageHost.Visibility = Visibility.Collapsed;
            _placeholderText.Text = text;
            _placeholderCard.Visibility = Visibility.Visible;
        }

        private ResizeDirection HitTestResizeEdge(Point pos)
        {
            if (Config.IsLocked || Config.IsClickThrough) return ResizeDirection.None;

            // Avoid intercepting clicks on the hover toolbar
            if (_toolbarPill.IsMouseOver) return ResizeDirection.None;

            bool left = pos.X <= ResizeEdgeMargin;
            bool right = pos.X >= (ActualWidth - ResizeEdgeMargin);
            bool top = pos.Y <= ResizeEdgeMargin;
            bool bottom = pos.Y >= (ActualHeight - ResizeEdgeMargin);

            if (top && left) return ResizeDirection.TopLeft;
            if (top && right) return ResizeDirection.TopRight;
            if (bottom && left) return ResizeDirection.BottomLeft;
            if (bottom && right) return ResizeDirection.BottomRight;
            if (left) return ResizeDirection.Left;
            if (right) return ResizeDirection.Right;
            if (top) return ResizeDirection.Top;
            if (bottom) return ResizeDirection.Bottom;
            return ResizeDirection.None;
        }

        private static Cursor CursorForResize(ResizeDirection dir)
        {
            switch (dir)
            {
                case ResizeDirection.Left:
                case ResizeDirection.Right:
                    return Cursors.SizeWE;
                case ResizeDirection.Top:
                case ResizeDirection.Bottom:
                    return Cursors.SizeNS;
                case ResizeDirection.TopLeft:
                case ResizeDirection.BottomRight:
                    return Cursors.SizeNWSE;
                case ResizeDirection.TopRight:
                case ResizeDirection.BottomLeft:
                    return Cursors.SizeNESW;
                default:
                    return Cursors.Arrow;
            }
        }

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (Config.DoubleClickToClose && !Config.IsLocked)
                {
                    RequestClose();
                }
                else
                {
                    OpenCurrentImage();
                }
                return;
            }

            if (Config.IsLocked)
            {
                ShowToast("已锁定，右键或托盘可解锁");
                return;
            }

            Point localPos = e.GetPosition(this);
            ResizeDirection hit = HitTestResizeEdge(localPos);

            Win32Desktop.GetCursorPos(out _dragStartCursorPx);
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _resizeStartWidth = Width;
            _resizeStartHeight = Height;
            _pendingGridValid = true;

            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                _dragMetrics = GetGridMetricsForWidget();
                _resizeStartGrid = new GridRect
                {
                    Col = Config.GridCol,
                    Row = Config.GridRow,
                    Cols = Config.GridCols,
                    Rows = Config.GridRows
                };
            }

            if (hit != ResizeDirection.None)
            {
                _isResizing = true;
                _resizeDir = hit;
                Cursor = CursorForResize(hit);
            }
            else
            {
                _isDragging = true;
            }

            CaptureMouse();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging && !_isResizing)
            {
                if (_isFrameHoverActive)
                {
                    ResizeDirection hoverDir = HitTestResizeEdge(e.GetPosition(this));
                    Cursor = CursorForResize(hoverDir);
                }
                else
                {
                    Cursor = Cursors.Arrow;
                }
                return;
            }

            Win32Desktop.POINT cur;
            Win32Desktop.GetCursorPos(out cur);

            double dpiX, dpiY;
            Win32Desktop.GetDpiScale(this, out dpiX, out dpiY);

            double dx = (cur.X - _dragStartCursorPx.X) / dpiX;
            double dy = (cur.Y - _dragStartCursorPx.Y) / dpiY;

            if (_isResizing)
            {
                HandleResizeMove(dx, dy);
                return;
            }

            Left = _dragStartLeft + dx;
            Top = _dragStartTop + dy;

            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                // Detect if cursor crossed onto another monitor and snap smoothly onto that monitor's grid
                WinForms.Screen cursorScreen = WinForms.Screen.FromPoint(new System.Drawing.Point(cur.X, cur.Y));
                if (_dragMetrics == null || !string.Equals(_dragMetrics.MonitorDeviceName, cursorScreen.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    _dragMetrics = GetGridMetricsForWidget(cursorScreen.DeviceName);
                }

                DesktopGridMetrics metrics = _dragMetrics;
                double hostOffX, hostOffY;
                GetDesktopHostOffsetDip(out hostOffX, out hostOffY);

                double screenLeft = Left + hostOffX;
                double screenTop = Top + hostOffY;

                GridRect rawSnap = GridSnapService.SnapPositionToGrid(
                    screenLeft, screenTop, Config.GridCols, Config.GridRows, metrics);

                GridRect resolved;
                bool isValid = GridSnapService.FindNearestFreeSlot(rawSnap, metrics, out resolved);
                bool autoShifted = isValid && (resolved.Col != rawSnap.Col || resolved.Row != rawSnap.Row);

                _pendingGridValid = isValid;
                _pendingGridRect = isValid ? resolved : rawSnap;

                Rect previewRect = GridSnapService.GridToScreenRect(_pendingGridRect, metrics);
                _gridPreview.ShowAt(previewRect, _pendingGridRect.Cols, _pendingGridRect.Rows, isValid, autoShifted);
            }
        }

        private void HandleResizeMove(double dx, double dy)
        {
            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                DesktopGridMetrics metrics = _dragMetrics ?? GetGridMetricsForWidget();

                int leftCol = _resizeStartGrid.Col;
                int rightCol = _resizeStartGrid.Col + _resizeStartGrid.Cols;
                int topRow = _resizeStartGrid.Row;
                int bottomRow = _resizeStartGrid.Row + _resizeStartGrid.Rows;

                int dCol = (int)Math.Round(dx / metrics.CellWidth);
                int dRow = (int)Math.Round(dy / metrics.CellHeight);

                if (_resizeDir == ResizeDirection.Left || _resizeDir == ResizeDirection.TopLeft || _resizeDir == ResizeDirection.BottomLeft)
                {
                    leftCol = Math.Max(0, Math.Min(rightCol - 1, leftCol + dCol));
                }
                if (_resizeDir == ResizeDirection.Right || _resizeDir == ResizeDirection.TopRight || _resizeDir == ResizeDirection.BottomRight)
                {
                    rightCol = Math.Max(leftCol + 1, Math.Min(metrics.MaxCols, rightCol + dCol));
                }
                if (_resizeDir == ResizeDirection.Top || _resizeDir == ResizeDirection.TopLeft || _resizeDir == ResizeDirection.TopRight)
                {
                    topRow = Math.Max(0, Math.Min(bottomRow - 1, topRow + dRow));
                }
                if (_resizeDir == ResizeDirection.Bottom || _resizeDir == ResizeDirection.BottomLeft || _resizeDir == ResizeDirection.BottomRight)
                {
                    bottomRow = Math.Max(topRow + 1, Math.Min(metrics.MaxRows, bottomRow + dRow));
                }

                GridRect cand = new GridRect
                {
                    Col = leftCol,
                    Row = topRow,
                    Cols = Math.Max(1, rightCol - leftCol),
                    Rows = Math.Max(1, bottomRow - topRow)
                };

                bool isValid = !metrics.HasAnyOccupiedCell(cand.Col, cand.Row, cand.Cols, cand.Rows);
                _pendingGridValid = isValid;
                _pendingGridRect = cand;

                Rect previewRect = GridSnapService.GridToScreenRect(cand, metrics);
                _gridPreview.ShowAt(previewRect, cand.Cols, cand.Rows, isValid, false);
                return;
            }

            bool affectsLeft = (_resizeDir == ResizeDirection.Left || _resizeDir == ResizeDirection.TopLeft || _resizeDir == ResizeDirection.BottomLeft);
            bool affectsRight = (_resizeDir == ResizeDirection.Right || _resizeDir == ResizeDirection.TopRight || _resizeDir == ResizeDirection.BottomRight);
            bool affectsTop = (_resizeDir == ResizeDirection.Top || _resizeDir == ResizeDirection.TopLeft || _resizeDir == ResizeDirection.TopRight);
            bool affectsBottom = (_resizeDir == ResizeDirection.Bottom || _resizeDir == ResizeDirection.BottomLeft || _resizeDir == ResizeDirection.BottomRight);

            if (Config.FixedFrameSize)
            {
                // Free independent width/height resizing when FixedFrameSize is enabled
                double freeW = _resizeStartWidth;
                double freeH = _resizeStartHeight;
                double freeLeft = _dragStartLeft;
                double freeTop = _dragStartTop;

                if (affectsLeft)
                {
                    freeW = Math.Max(80.0, Math.Min(2000.0, _resizeStartWidth - dx));
                    freeLeft = _dragStartLeft + (_resizeStartWidth - freeW);
                }
                else if (affectsRight)
                {
                    freeW = Math.Max(80.0, Math.Min(2000.0, _resizeStartWidth + dx));
                }

                if (affectsTop)
                {
                    freeH = Math.Max(80.0, Math.Min(2000.0, _resizeStartHeight - dy));
                    freeTop = _dragStartTop + (_resizeStartHeight - freeH);
                }
                else if (affectsBottom)
                {
                    freeH = Math.Max(80.0, Math.Min(2000.0, _resizeStartHeight + dy));
                }

                Width = freeW;
                Height = freeH;
                Left = freeLeft;
                Top = freeTop;
                return;
            }

            // Free mode (adaptive): aspect-ratio-preserving smooth resize with opposite edge anchored
            double aspect = _hasImage
                ? _currentImageAspectRatio
                : (_resizeStartHeight > 0 ? (_resizeStartWidth / _resizeStartHeight) : 1.0);
            if (aspect <= 0.05 || double.IsNaN(aspect) || double.IsInfinity(aspect)) aspect = 1.0;

            double candW = _resizeStartWidth;
            double candH = _resizeStartHeight;

            if ((affectsLeft || affectsRight) && !(affectsTop || affectsBottom))
            {
                candW = affectsLeft ? (_resizeStartWidth - dx) : (_resizeStartWidth + dx);
                candH = candW / aspect;
            }
            else if ((affectsTop || affectsBottom) && !(affectsLeft || affectsRight))
            {
                candH = affectsTop ? (_resizeStartHeight - dy) : (_resizeStartHeight + dy);
                candW = candH * aspect;
            }
            else
            {
                double wFromX = affectsLeft ? (_resizeStartWidth - dx) : (_resizeStartWidth + dx);
                double hFromY = affectsTop ? (_resizeStartHeight - dy) : (_resizeStartHeight + dy);
                if (Math.Abs(dx) >= Math.Abs(dy))
                {
                    candW = wFromX;
                    candH = candW / aspect;
                }
                else
                {
                    candH = hFromY;
                    candW = candH * aspect;
                }
            }

            double longEdge = Math.Max(100.0, Math.Min(2000.0, Math.Max(candW, candH)));
            double newW = aspect >= 1.0 ? longEdge : Math.Max(60.0, longEdge * aspect);
            double newH = aspect >= 1.0 ? Math.Max(60.0, longEdge / aspect) : longEdge;

            double newLeft = _dragStartLeft;
            double newTop = _dragStartTop;

            if (affectsLeft)
            {
                newLeft = _dragStartLeft + (_resizeStartWidth - newW);
            }
            else if (!affectsRight)
            {
                newLeft = _dragStartLeft + ((_resizeStartWidth - newW) / 2.0);
            }

            if (affectsTop)
            {
                newTop = _dragStartTop + (_resizeStartHeight - newH);
            }
            else if (!affectsBottom)
            {
                newTop = _dragStartTop + ((_resizeStartHeight - newH) / 2.0);
            }

            Width = newW;
            Height = newH;
            Left = newLeft;
            Top = newTop;
        }

        private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging && !_isResizing) return;

            bool wasResizing = _isResizing;
            _isDragging = false;
            _isResizing = false;
            _resizeDir = ResizeDirection.None;
            ReleaseMouseCapture();
            _gridPreview.HidePreview();
            Cursor = Cursors.Arrow;

            if (wasResizing)
            {
                if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
                {
                    _dragMetrics = null;
                    if (_pendingGridValid)
                    {
                        Config.GridCol = _pendingGridRect.Col;
                        Config.GridRow = _pendingGridRect.Row;
                        Config.GridCols = _pendingGridRect.Cols;
                        Config.GridRows = _pendingGridRect.Rows;
                        CaptureStableGridArea(GetGridMetricsForWidget());
                        ApplyGeometryForCurrentState();
                        SyncAspectRatioFilter(true);
                        ShowToast(string.Format("图标网格 {0}×{1}", Config.GridCols, Config.GridRows));
                    }
                    else
                    {
                        ShowToast("目标区域有桌面图标，已恢复原尺寸");
                    }
                }
                else
                {
                    Config.Left = Left;
                    Config.Top = Top;
                    Config.FixedWidth = Math.Max(80.0, Math.Min(2000.0, Width));
                    Config.FixedHeight = Math.Max(80.0, Math.Min(2000.0, Height));
                    Config.BaseLongEdge = Math.Max(100.0, Math.Min(2000.0, Math.Max(Width, Height)));
                    SyncAspectRatioFilter(true);
                }

                NotifyConfigChanged();
                if (!IsMouseOver) DeactivateFrameHover();
                return;
            }

            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                DesktopGridMetrics metrics = _dragMetrics ?? GetGridMetricsForWidget();
                _dragMetrics = null;

                double hostOffX, hostOffY;
                GetDesktopHostOffsetDip(out hostOffX, out hostOffY);

                GridRect rawSnap = GridSnapService.SnapPositionToGrid(
                    Left + hostOffX, Top + hostOffY, Config.GridCols, Config.GridRows, metrics);

                GridRect resolved;
                if (GridSnapService.FindNearestFreeSlot(rawSnap, metrics, out resolved))
                {
                    Config.MonitorDeviceName = metrics.MonitorDeviceName;
                    Config.GridCol = resolved.Col;
                    Config.GridRow = resolved.Row;
                    if (resolved.Col != rawSnap.Col || resolved.Row != rawSnap.Row)
                    {
                        ShowToast("已自动避让桌面图标并吸附到附近空位");
                    }
                }
                else
                {
                    ShowToast("此处有桌面图标且无可用空位，已恢复原位");
                }

                ApplyGeometryForCurrentState();
            }
            else
            {
                Config.Left = Left;
                Config.Top = Top;
            }

            NotifyConfigChanged();
            if (!IsMouseOver) DeactivateFrameHover();
        }

        private void OnLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (!_isDragging && !_isResizing) return;

            _isDragging = false;
            _isResizing = false;
            _resizeDir = ResizeDirection.None;
            _dragMetrics = null;
            _gridPreview.HidePreview();
            Cursor = Cursors.Arrow;
            ApplyGeometryForCurrentState();
            if (!IsMouseOver) DeactivateFrameHover();
        }

        private void OnMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Config.IsLocked) return;

            bool ctrlDown = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (ctrlDown)
            {
                double step = e.Delta > 0 ? 0.05 : -0.05;
                Config.Opacity = Math.Max(0.15, Math.Min(1.0, Config.Opacity + step));
                Opacity = Config.Opacity;
                ShowToast(string.Format("透明度 {0}%", (int)Math.Round(Config.Opacity * 100)));
                NotifyConfigChanged();
                if (!IsMouseOver) DeactivateFrameHover();
                return;
            }

            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                DesktopGridMetrics metrics = GetGridMetricsForWidget();
                GridRect current = new GridRect
                {
                    Col = Config.GridCol,
                    Row = Config.GridRow,
                    Cols = Config.GridCols,
                    Rows = Config.GridRows
                };
                double ratio = _hasImage ? _currentImageAspectRatio : 1.0;
                GridRect scaled;
                if (GridSnapService.ScaleGridStep(current, e.Delta > 0 ? 1 : -1, ratio, metrics, out scaled))
                {
                    Config.GridCol = scaled.Col;
                    Config.GridRow = scaled.Row;
                    Config.GridCols = scaled.Cols;
                    Config.GridRows = scaled.Rows;
                    CaptureStableGridArea(metrics);
                    ApplyGeometryForCurrentState();
                    SyncAspectRatioFilter(true);
                    ShowToast(string.Format("图标网格 {0}×{1}", Config.GridCols, Config.GridRows));
                }
                else
                {
                    ShowToast("周边有桌面图标，无法继续放大");
                }
            }
            else
            {
                double factor = e.Delta > 0 ? 1.08 : 0.92;
                if (Config.FixedFrameSize)
                {
                    double oldCenterX = Left + (Width / 2.0);
                    double oldCenterY = Top + (Height / 2.0);
                    Config.FixedWidth = Math.Max(80, Math.Min(2000, Config.FixedWidth * factor));
                    Config.FixedHeight = Math.Max(80, Math.Min(2000, Config.FixedHeight * factor));
                    Config.Left = oldCenterX - (Config.FixedWidth / 2.0);
                    Config.Top = oldCenterY - (Config.FixedHeight / 2.0);
                }
                else
                {
                    Config.BaseLongEdge = Math.Max(100, Math.Min(2000, Config.BaseLongEdge * factor));
                }
                ApplyGeometryForCurrentState();
            }

            NotifyConfigChanged();
            if (!IsMouseOver) DeactivateFrameHover();
        }

        private void ActivateFrameHover()
        {
            if (Config.IsClickThrough) return;
            if (!_isFrameHoverActive)
            {
                _isFrameHoverActive = true;
                _rootGrid.Background = ActiveHitTestBrush;
                SetHoverVisible(true);
            }
        }

        private void DeactivateFrameHover()
        {
            _isFrameHoverActive = false;
            _rootGrid.Background = Brushes.Transparent;
            SetHoverVisible(false);
            Cursor = Cursors.Arrow;
        }

        private double GetCurrentFrameAspectRatio()
        {
            if (Config.PlacementMode == PlacementMode.DesktopIconGrid)
            {
                DesktopGridMetrics m = GetGridMetricsForWidget();
                double pad = Math.Max(0, Config.GridIconSpacing) * 2.0;
                double w = Math.Max(20, (Math.Max(1, Config.GridCols) * m.CellWidth) - pad);
                double h = Math.Max(20, (Math.Max(1, Config.GridRows) * m.CellHeight) - pad);
                return h > 0 ? (w / h) : 1.0;
            }
            else
            {
                double w = Config.FixedWidth > 10 ? Config.FixedWidth : ActualWidth;
                double h = Config.FixedHeight > 10 ? Config.FixedHeight : ActualHeight;
                return h > 0 ? (w / h) : 1.0;
            }
        }

        private void SyncAspectRatioFilter(bool switchImageIfMismatch, bool showResultToast = false)
        {
            if (IsSingleImageMode) return;
            if (Config.IsPaused && _hasImage)
            {
                switchImageIfMismatch = false;
            }
            bool enableFilter = Config.FixedFrameSize && Config.FilterSimilarAspectRatio;
            double frameRatio = GetCurrentFrameAspectRatio();

            _imageProvider.SetAspectRatioFilterAsync(enableFilter, frameRatio, delegate(int activeCount, int totalCount)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    bool stillEnabled = Config.FixedFrameSize && Config.FilterSimilarAspectRatio;
                    if (stillEnabled)
                    {
                        if (totalCount > 0 && activeCount == 0)
                        {
                            ShowPlaceholder("暂无与图框近似比例的图片\n可调整图框比例或右键关闭筛选");
                        }
                        else if (switchImageIfMismatch && activeCount > 0 &&
                                 (!_hasImage || !_imageProvider.DoesFileMatchCurrentFilter(_imageProvider.CurrentFile)))
                        {
                            ShowNextImage();
                        }

                        if (showResultToast)
                        {
                            ShowToast(string.Format("近似比例筛选完成（{0}/{1} 张）", activeCount, totalCount));
                        }
                    }
                    else
                    {
                        if (!_hasImage && activeCount > 0)
                        {
                            ShowNextImage();
                        }
                        if (showResultToast)
                        {
                            ShowToast("已显示文件夹内全部图片");
                        }
                    }
                }));
            });
        }

        private bool IsFrameLargeEnoughForToolbar()
        {
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : Height;
            return w >= MinToolbarWidth && h >= MinToolbarHeight;
        }

        private void UpdateToolbarVisibilityForSize()
        {
            if (!IsFrameLargeEnoughForToolbar())
            {
                _toolbarPill.BeginAnimation(UIElement.OpacityProperty, null);
                _toolbarPill.Opacity = 0;
                _toolbarPill.Visibility = Visibility.Collapsed;
            }
            else if (_isFrameHoverActive && !Config.IsClickThrough)
            {
                _toolbarPill.Visibility = Visibility.Visible;
                _toolbarPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120)));
            }
        }

        private void SetHoverVisible(bool visible)
        {
            if (Config.IsClickThrough) visible = false;
            double target = visible ? 1.0 : 0.0;
            DoubleAnimation frameAnim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(140));
            _hoverFrame.BeginAnimation(UIElement.OpacityProperty, frameAnim);

            if (visible && IsFrameLargeEnoughForToolbar())
            {
                _toolbarPill.Visibility = Visibility.Visible;
                _toolbarPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)));
            }
            else
            {
                _toolbarPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
                if (!IsFrameLargeEnoughForToolbar())
                {
                    _toolbarPill.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void UpdateToolbarVisuals()
        {
            _lockBtn.Content = Config.IsLocked ? "🔒" : "🔓";
            Visibility navVis = IsStaticSingleDisplay ? Visibility.Collapsed : Visibility.Visible;
            _prevBtn.Visibility = navVis;
            _nextBtn.Visibility = navVis;
        }

        private void ShowToast(string message)
        {
            _statusToast.Text = message;
            _statusToast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void TogglePause()
        {
            Config.IsPaused = !Config.IsPaused;
            if (Config.IsPaused)
            {
                string current = _imageProvider.CurrentFile;
                if (!string.IsNullOrEmpty(current) && File.Exists(current))
                {
                    Config.PausedImagePath = current;
                }
                _slideTimer.Stop();
                UpdateToolbarVisuals();
                ShowToast("已暂停轮播，固定展示当前图片");
            }
            else
            {
                Config.PausedImagePath = string.Empty;
                UpdateToolbarVisuals();
                RestartSlideTimer();
                if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio)
                {
                    SyncAspectRatioFilter(true);
                }
                ShowToast("已恢复文件夹自动轮播");
            }
            NotifyConfigChanged();
        }

        private void ToggleLock()
        {
            Config.IsLocked = !Config.IsLocked;
            UpdateToolbarVisuals();
            ShowToast(Config.IsLocked ? "已锁定位置与大小" : "已解锁");
            NotifyConfigChanged();
        }

        private void SwitchPlacementMode(PlacementMode targetMode)
        {
            if (Config.PlacementMode == targetMode) return;

            if (targetMode == PlacementMode.DesktopIconGrid)
            {
                // Detect the exact monitor this widget is currently on so it snaps in place on secondary monitors too
                WinForms.Screen currentScreen = Win32Desktop.FindScreenFromDipPoint(this, Left + (Width / 2.0), Top + (Height / 2.0));
                Config.MonitorDeviceName = currentScreen.DeviceName;
                DesktopGridMetrics metrics = GetGridMetricsForWidget(currentScreen.DeviceName);

                int estCols = Math.Max(1, (int)Math.Round(Width / metrics.CellWidth));
                int estRows = Math.Max(1, (int)Math.Round(Height / metrics.CellHeight));
                GridRect rawSnap = GridSnapService.SnapPositionToGrid(Left, Top, estCols, estRows, metrics);
                GridRect freeSnap = GridSnapService.FindBestFreeSlotWithShrink(rawSnap, metrics);
                Config.GridCol = freeSnap.Col;
                Config.GridRow = freeSnap.Row;
                Config.GridCols = freeSnap.Cols;
                Config.GridRows = freeSnap.Rows;
                CaptureStableGridArea(metrics);
            }
            else
            {
                DesktopGridMetrics metrics = GetGridMetricsForWidget();
                // Convert current grid screen rect back to free mode coordinates before detaching
                Rect screenRect = GridSnapService.GridToScreenRect(new GridRect
                {
                    Col = Config.GridCol,
                    Row = Config.GridRow,
                    Cols = Config.GridCols,
                    Rows = Config.GridRows
                }, metrics);
                Config.Left = screenRect.Left;
                Config.Top = screenRect.Top;
                Config.FixedWidth = Math.Max(80, Math.Min(2000, screenRect.Width));
                Config.FixedHeight = Math.Max(80, Math.Min(2000, screenRect.Height));
                Config.BaseLongEdge = Math.Max(100, Math.Max(screenRect.Width, screenRect.Height));
            }

            Config.PlacementMode = targetMode;
            ApplyPlacementAndLayer();
            ApplyGeometryForCurrentState();
            SyncAspectRatioFilter(true, Config.FixedFrameSize && Config.FilterSimilarAspectRatio);

            if (targetMode == PlacementMode.Free)
            {
                // Ensure the detached top-level window is positioned and composited cleanly
                if (Config.LayerMode == LayerMode.DesktopBottom)
                {
                    Win32Desktop.SendToDesktopLayer(_hwnd);
                }
                Visibility = Visibility.Visible;
                InvalidateVisual();
            }

            ShowToast(targetMode == PlacementMode.DesktopIconGrid
                ? "已切换：桌面图标同层 & 自动避让图标"
                : "已切换：常规自由模式");
            NotifyConfigChanged();
            if (!IsMouseOver) DeactivateFrameHover();
        }

        private void PromptSelectSingleImage()
        {
            using (WinForms.OpenFileDialog dlg = new WinForms.OpenFileDialog())
            {
                dlg.Title = "选择要在桌面固定显示的单张图片";
                dlg.Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp|所有文件 (*.*)|*.*";
                if (!string.IsNullOrEmpty(Config.SingleImagePath) && File.Exists(Config.SingleImagePath))
                {
                    dlg.InitialDirectory = Path.GetDirectoryName(Config.SingleImagePath);
                }
                else if (!string.IsNullOrEmpty(Config.FolderPath) && Directory.Exists(Config.FolderPath))
                {
                    dlg.InitialDirectory = Config.FolderPath;
                }

                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    ApplySingleImageSelection(dlg.FileName);
                }
            }
        }

        private void ApplySingleImageSelection(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            Config.SingleImagePath = filePath;
            Config.PausedImagePath = string.Empty;
            Config.IsPaused = false;
            Config.FolderPath = string.Empty;
            _imageProvider.SetFolder(string.Empty, false);
            _slideTimer.Stop();
            UpdateToolbarVisuals();
            LoadImageFile(filePath);
            ShowToast("已打开单张图片");
            NotifyConfigChanged();
        }

        private void PromptSelectFolder()
        {
            using (WinForms.FolderBrowserDialog dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "选择用于桌面贴图轮播的图片文件夹";
                if (!string.IsNullOrEmpty(Config.FolderPath) && Directory.Exists(Config.FolderPath))
                {
                    dlg.SelectedPath = Config.FolderPath;
                }

                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    ApplyFolderSelection(dlg.SelectedPath);
                }
            }
        }

        private void ApplyFolderSelection(string folderPath)
        {
            Config.SingleImagePath = string.Empty;
            Config.PausedImagePath = string.Empty;
            Config.IsPaused = false;
            Config.FolderPath = folderPath;
            UpdateToolbarVisuals();
            _imageProvider.SetFolder(Config.FolderPath, Config.IncludeSubfolders);
            if (_imageProvider.TotalCount == 0)
            {
                ShowPlaceholder("所选文件夹内暂无图片\n支持 PNG/JPG/WebP/GIF/BMP");
            }
            else if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio)
            {
                double targetRatio = GetCurrentFrameAspectRatio();
                string quickPick = _imageProvider.PickQuickInitialImage(true, targetRatio, null);
                if (!string.IsNullOrEmpty(quickPick))
                {
                    LoadImageFile(quickPick);
                }
                SyncAspectRatioFilter(true, true);
            }
            else
            {
                SyncAspectRatioFilter(false);
                ShowNextImage();
                ShowToast(string.Format("已加载 {0} 张图片", _imageProvider.TotalCount));
            }
            RestartSlideTimer();
            NotifyConfigChanged();
        }

        private void RestartSlideTimer()
        {
            _slideTimer.Stop();
            if (!IsSingleImageMode && !Config.IsPaused && Config.IntervalSeconds > 0)
            {
                _slideTimer.Interval = TimeSpan.FromSeconds(Config.IntervalSeconds);
                _slideTimer.Start();
            }
        }

        private void OpenCurrentImage()
        {
            string file = GetCurrentDisplayedFilePath();
            if (string.IsNullOrEmpty(file) || !File.Exists(file))
            {
                ShowToast("当前没有可打开的图片");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
            catch
            {
                ShowToast("无法打开当前图片");
            }
        }

        private void RevealCurrentImageInExplorer()
        {
            string file = GetCurrentDisplayedFilePath();
            if (string.IsNullOrEmpty(file) || !File.Exists(file))
            {
                ShowToast("当前没有可定位的图片");
                return;
            }

            try
            {
                Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }
            catch
            {
                ShowToast("无法打开资源管理器");
            }
        }

        private void OpenContextMenu()
        {
            ContextMenu menu = new ContextMenu();

            // 1. 当前图片操作
            string currentPath = GetCurrentDisplayedFilePath();
            bool hasCurrentFile = !string.IsNullOrEmpty(currentPath) && File.Exists(currentPath);
            MenuItem openImgItem = MakeMenuItem("打开当前图片", false, delegate { OpenCurrentImage(); });
            openImgItem.IsEnabled = hasCurrentFile;
            MenuItem revealImgItem = MakeMenuItem("在资源管理器中定位图片", false, delegate { RevealCurrentImageInExplorer(); });
            revealImgItem.IsEnabled = hasCurrentFile;

            menu.Items.Add(openImgItem);
            menu.Items.Add(revealImgItem);
            menu.Items.Add(new Separator());

            // 2. 图片源与轮播控制
            menu.Items.Add(MakeMenuItem("选择单张图片...", false, delegate { PromptSelectSingleImage(); }));
            menu.Items.Add(MakeMenuItem("选择图片文件夹...", false, delegate { PromptSelectFolder(); }));

            if (!IsSingleImageMode && !string.IsNullOrEmpty(Config.FolderPath))
            {
                menu.Items.Add(MakeMenuItem(
                    Config.IsPaused ? "已暂停轮播（点击恢复轮播）" : "暂停轮播（固定当前图片）",
                    Config.IsPaused,
                    delegate { TogglePause(); }));

                if (!Config.IsPaused)
                {
                    menu.Items.Add(MakeMenuItem("包含子文件夹", Config.IncludeSubfolders, delegate
                    {
                        Config.IncludeSubfolders = !Config.IncludeSubfolders;
                        _imageProvider.SetFolder(Config.FolderPath, Config.IncludeSubfolders);
                        SyncAspectRatioFilter(true);
                        NotifyConfigChanged();
                    }));

                    MenuItem playbackMenu = new MenuItem { Header = "轮播与历史" };
                    playbackMenu.Items.Add(MakeMenuItem("下一张（随机）", false, delegate { ShowNextImage(true); }));
                    playbackMenu.Items.Add(MakeMenuItem("上一张", false, delegate { ShowPreviousImage(true); }));
                    playbackMenu.Items.Add(new Separator());

                    MenuItem intervalMenu = new MenuItem { Header = "切换间隔" };
                    int[] intervals = new int[] { 0, 10, 30, 60, 300, 1800 };
                    string[] labels = new string[] { "仅手动切换", "10 秒", "30 秒", "1 分钟", "5 分钟", "30 分钟" };
                    for (int i = 0; i < intervals.Length; i++)
                    {
                        int sec = intervals[i];
                        intervalMenu.Items.Add(MakeMenuItem(labels[i], Config.IntervalSeconds == sec, delegate
                        {
                            Config.IntervalSeconds = sec;
                            RestartSlideTimer();
                            NotifyConfigChanged();
                        }));
                    }
                    playbackMenu.Items.Add(intervalMenu);

                    MenuItem historyMenu = new MenuItem { Header = "播放历史" };
                    List<string> recent = _imageProvider.GetRecentHistory(12);
                    if (recent.Count == 0)
                    {
                        historyMenu.Items.Add(new MenuItem { Header = "（暂无记录）", IsEnabled = false });
                    }
                    else
                    {
                        foreach (string file in recent)
                        {
                            string captured = file;
                            bool isCurrent = string.Equals(captured, _imageProvider.CurrentFile, StringComparison.OrdinalIgnoreCase);
                            historyMenu.Items.Add(MakeMenuItem(Path.GetFileName(captured), isCurrent, delegate
                            {
                                if (LoadImageFile(_imageProvider.JumpToFile(captured)))
                                {
                                    RestartSlideTimer();
                                }
                            }));
                        }
                    }
                    playbackMenu.Items.Add(historyMenu);
                    menu.Items.Add(playbackMenu);
                }
            }

            menu.Items.Add(new Separator());

            // 3. 放置与尺寸模式
            MenuItem placementMenu = new MenuItem { Header = "放置模式" };
            placementMenu.Items.Add(MakeMenuItem("常规自由模式", Config.PlacementMode == PlacementMode.Free, delegate
            {
                SwitchPlacementMode(PlacementMode.Free);
            }));
            placementMenu.Items.Add(MakeMenuItem("桌面图标同层 & 网格对齐", Config.PlacementMode == PlacementMode.DesktopIconGrid, delegate
            {
                SwitchPlacementMode(PlacementMode.DesktopIconGrid);
            }));
            menu.Items.Add(placementMenu);

            if (Config.PlacementMode == PlacementMode.Free)
            {
                MenuItem layerMenu = new MenuItem { Header = "窗口图层" };
                layerMenu.Items.Add(MakeMenuItem("背景图层（桌面图标之下、壁纸之上）", Config.LayerMode == LayerMode.WallpaperBackground, delegate
                {
                    Config.LayerMode = LayerMode.WallpaperBackground;
                    ApplyPlacementAndLayer();
                    ApplyGeometryForCurrentState();
                    NotifyConfigChanged();
                }));
                layerMenu.Items.Add(MakeMenuItem("贴在桌面层（不遮挡窗口）", Config.LayerMode == LayerMode.DesktopBottom, delegate
                {
                    Config.LayerMode = LayerMode.DesktopBottom;
                    ApplyPlacementAndLayer();
                    ApplyGeometryForCurrentState();
                    NotifyConfigChanged();
                }));
                layerMenu.Items.Add(MakeMenuItem("始终置顶", Config.LayerMode == LayerMode.AlwaysOnTop, delegate
                {
                    Config.LayerMode = LayerMode.AlwaysOnTop;
                    ApplyPlacementAndLayer();
                    ApplyGeometryForCurrentState();
                    NotifyConfigChanged();
                }));
                menu.Items.Add(layerMenu);
            }
            else
            {
                bool occupancyOn = IsGridOccupancyEnabled();
                menu.Items.Add(MakeMenuItem("网格占位防重叠（图标与图框互不重叠）", occupancyOn, delegate
                {
                    Action<bool> handler = GridOccupancyToggleRequested;
                    if (handler != null) handler(!occupancyOn);
                }));

                MenuItem avoidIconsItem = MakeMenuItem("自动避让桌面图标（关闭则自动移开图标）", Config.AvoidDesktopIcons, delegate
                {
                    Config.AvoidDesktopIcons = !Config.AvoidDesktopIcons;
                    ApplyGeometryForCurrentState();
                    ShowToast(Config.AvoidDesktopIcons
                        ? "已开启：图框自动避让桌面图标"
                        : "已关闭：自动移动桌面图标避让图框");
                    NotifyConfigChanged();
                });
                avoidIconsItem.IsEnabled = occupancyOn;
                menu.Items.Add(avoidIconsItem);

                MenuItem gridLayoutMenu = new MenuItem { Header = "网格间距与边缘位置" };

                MenuItem spacingMenu = new MenuItem { Header = "与周边图标间距（内边距）" };
                double[] spacings = new double[] { 0, 8, 12, 20 };
                string[] spacingLabels = new string[] { "0px（无间距）", "8px（紧凑）", "12px（标准）", "20px（宽松）" };
                bool spacingMatchedPreset = false;
                for (int i = 0; i < spacings.Length; i++)
                {
                    double sp = spacings[i];
                    bool isSel = Math.Abs(Config.GridIconSpacing - sp) < 0.5;
                    if (isSel) spacingMatchedPreset = true;
                    spacingMenu.Items.Add(MakeMenuItem(spacingLabels[i], isSel, delegate
                    {
                        Config.GridIconSpacing = sp;
                        ApplyGridVisualPositionOnly();
                        SyncAspectRatioFilter(true);
                        NotifyConfigChanged();
                    }));
                }
                spacingMenu.Items.Add(new Separator());
                string customSpacingLabel = spacingMatchedPreset
                    ? "自定义..."
                    : string.Format("自定义（当前 {0}px）...", (int)Math.Round(Config.GridIconSpacing));
                spacingMenu.Items.Add(MakeMenuItem(customSpacingLabel, !spacingMatchedPreset, delegate
                {
                    int val;
                    if (PromptIntValue("自定义与周边图标间距", "请输入内边距像素值（0 ~ 80）：", (int)Math.Round(Config.GridIconSpacing), 0, 80, out val))
                    {
                        Config.GridIconSpacing = val;
                        ApplyGridVisualPositionOnly();
                        SyncAspectRatioFilter(true);
                        NotifyConfigChanged();
                    }
                }));
                gridLayoutMenu.Items.Add(spacingMenu);

                int[] offsets = new int[] { -20, -10, 0, 10, 20 };
                MenuItem offsetXMenu = new MenuItem { Header = "框内图片水平偏移" };
                MenuItem offsetYMenu = new MenuItem { Header = "框内图片垂直偏移" };
                bool offsetXMatched = false;
                bool offsetYMatched = false;
                for (int i = 0; i < offsets.Length; i++)
                {
                    int off = offsets[i];
                    string labelX = off == 0 ? "0px（居中）"
                        : (off == -20 ? "-20px（左）"
                        : (off == 20 ? "+20px（右）"
                        : (off > 0 ? string.Format("+{0}px", off) : string.Format("{0}px", off))));
                    string labelY = off == 0 ? "0px（居中）"
                        : (off == -20 ? "-20px（上）"
                        : (off == 20 ? "+20px（下）"
                        : (off > 0 ? string.Format("+{0}px", off) : string.Format("{0}px", off))));

                    bool selX = Config.GridEdgeOffsetX == off;
                    bool selY = Config.GridEdgeOffsetY == off;
                    if (selX) offsetXMatched = true;
                    if (selY) offsetYMatched = true;

                    offsetXMenu.Items.Add(MakeMenuItem(labelX, selX, delegate
                    {
                        Config.GridEdgeOffsetX = off;
                        UpdateImageInnerOffset();
                        NotifyConfigChanged();
                    }));
                    offsetYMenu.Items.Add(MakeMenuItem(labelY, selY, delegate
                    {
                        Config.GridEdgeOffsetY = off;
                        UpdateImageInnerOffset();
                        NotifyConfigChanged();
                    }));
                }

                offsetXMenu.Items.Add(new Separator());
                string customOffsetXLabel = offsetXMatched
                    ? "自定义..."
                    : string.Format("自定义（当前 {0}px）...", Config.GridEdgeOffsetX > 0 ? "+" + Config.GridEdgeOffsetX : Config.GridEdgeOffsetX.ToString());
                offsetXMenu.Items.Add(MakeMenuItem(customOffsetXLabel, !offsetXMatched, delegate
                {
                    int val;
                    if (PromptIntValue("自定义框内图片水平偏移", "请输入水平偏移像素（-300 ~ +300，负值向左、正值向右，自动防越界）：", Config.GridEdgeOffsetX, -300, 300, out val))
                    {
                        Config.GridEdgeOffsetX = val;
                        UpdateImageInnerOffset();
                        NotifyConfigChanged();
                    }
                }));

                offsetYMenu.Items.Add(new Separator());
                string customOffsetYLabel = offsetYMatched
                    ? "自定义..."
                    : string.Format("自定义（当前 {0}px）...", Config.GridEdgeOffsetY > 0 ? "+" + Config.GridEdgeOffsetY : Config.GridEdgeOffsetY.ToString());
                offsetYMenu.Items.Add(MakeMenuItem(customOffsetYLabel, !offsetYMatched, delegate
                {
                    int val;
                    if (PromptIntValue("自定义框内图片垂直偏移", "请输入垂直偏移像素（-300 ~ +300，负值向上、正值向下，自动防越界）：", Config.GridEdgeOffsetY, -300, 300, out val))
                    {
                        Config.GridEdgeOffsetY = val;
                        UpdateImageInnerOffset();
                        NotifyConfigChanged();
                    }
                }));

                gridLayoutMenu.Items.Add(offsetXMenu);
                gridLayoutMenu.Items.Add(offsetYMenu);
                menu.Items.Add(gridLayoutMenu);
            }

            menu.Items.Add(MakeMenuItem("固定图框大小（图片在框内等比适应）", Config.FixedFrameSize, delegate
            {
                Config.FixedFrameSize = !Config.FixedFrameSize;
                if (Config.FixedFrameSize)
                {
                    Config.FixedWidth = Math.Max(80, Math.Min(2000, Width));
                    Config.FixedHeight = Math.Max(80, Math.Min(2000, Height));
                    Config.GridResizeStrategy = GridResizeStrategy.FixedGrid;
                    ShowToast("已开启：固定图框大小");
                }
                else
                {
                    Config.GridResizeStrategy = GridResizeStrategy.AutoAdaptGrid;
                    ShowToast("已关闭：图框随图片比例自适应");
                }
                ApplyGeometryForCurrentState();
                SyncAspectRatioFilter(true);
                NotifyConfigChanged();
            }));

            if (!IsStaticSingleDisplay && !string.IsNullOrEmpty(Config.FolderPath))
            {
                string filterHeader;
                if (Config.FixedFrameSize && Config.FilterSimilarAspectRatio)
                {
                    filterHeader = _imageProvider.IsFiltering
                        ? "仅显示近似比例图片（正在筛选...）"
                        : (_imageProvider.TotalCount > 0
                            ? string.Format("仅显示近似比例图片（匹配 {0}/{1} 张）", _imageProvider.ActiveCount, _imageProvider.TotalCount)
                            : "仅显示近似比例图片（固定图框生效）");
                }
                else
                {
                    filterHeader = "仅显示近似比例图片（固定图框生效）";
                }
                MenuItem aspectFilterItem = MakeMenuItem(filterHeader, Config.FilterSimilarAspectRatio, delegate
                {
                    Config.FilterSimilarAspectRatio = !Config.FilterSimilarAspectRatio;
                    if (Config.FilterSimilarAspectRatio)
                    {
                        ShowToast("正在筛选近似比例图片...");
                    }
                    SyncAspectRatioFilter(true, true);
                    NotifyConfigChanged();
                });
                aspectFilterItem.IsEnabled = Config.FixedFrameSize;
                menu.Items.Add(aspectFilterItem);
            }

            menu.Items.Add(new Separator());

            // 4. 外观与交互
            MenuItem appearanceMenu = new MenuItem { Header = "外观与交互" };

            MenuItem fitModeMenu = new MenuItem { Header = "图片适应模式" };
            ImageFitMode[] fitModes = new ImageFitMode[]
            {
                ImageFitMode.Fill,
                ImageFitMode.Fit,
                ImageFitMode.Stretch,
                ImageFitMode.Tile,
                ImageFitMode.Center
            };
            string[] fitModeLabels = new string[]
            {
                "填充（等比铺满裁剪）",
                "适应（等比完整显示）",
                "拉伸（拉伸填满图框）",
                "平铺（原尺寸平铺）",
                "居中（原尺寸居中）"
            };
            for (int i = 0; i < fitModes.Length; i++)
            {
                ImageFitMode mode = fitModes[i];
                string label = fitModeLabels[i];
                fitModeMenu.Items.Add(MakeMenuItem(label, Config.ImageFitMode == mode, delegate
                {
                    Config.ImageFitMode = mode;
                    ApplyImageFitMode();
                    NotifyConfigChanged();
                }));
            }
            appearanceMenu.Items.Add(fitModeMenu);

            MenuItem cornerMenu = new MenuItem { Header = "图片四角柔和圆角" };
            double[] radii = new double[] { 0, 8, 16, 28 };
            string[] radiusLabels = new string[] { "直角（无圆角）", "微圆角（8px）", "柔和圆角（16px）", "大圆角（28px）" };
            for (int i = 0; i < radii.Length; i++)
            {
                double rad = radii[i];
                bool isSel = Math.Abs(Config.CornerRadius - rad) < 0.5;
                cornerMenu.Items.Add(MakeMenuItem(radiusLabels[i], isSel, delegate
                {
                    Config.CornerRadius = rad;
                    UpdateImageCornerClip();
                    NotifyConfigChanged();
                }));
            }
            appearanceMenu.Items.Add(cornerMenu);

            appearanceMenu.Items.Add(MakeMenuItem("切图淡入淡出动效", Config.EnableFadeTransition, delegate
            {
                Config.EnableFadeTransition = !Config.EnableFadeTransition;
                NotifyConfigChanged();
            }));
            appearanceMenu.Items.Add(MakeMenuItem("允许双击关闭贴图（关闭后双击打开图片）", Config.DoubleClickToClose, delegate
            {
                Config.DoubleClickToClose = !Config.DoubleClickToClose;
                NotifyConfigChanged();
            }));
            menu.Items.Add(appearanceMenu);

            menu.Items.Add(MakeMenuItem("锁定位置与大小", Config.IsLocked, delegate { ToggleLock(); }));
            menu.Items.Add(MakeMenuItem("开启鼠标穿透（Ctrl+Alt+L 解除）", Config.IsClickThrough, delegate
            {
                SetClickThroughState(!Config.IsClickThrough);
            }));

            menu.Items.Add(new Separator());

            // 5. 窗口管理
            menu.Items.Add(MakeMenuItem("复制一个新贴图窗口", false, delegate
            {
                Action<PinWidgetWindow> handler = DuplicateRequested;
                if (handler != null) handler(this);
            }));
            menu.Items.Add(MakeMenuItem("关闭此贴图", false, delegate { RequestClose(); }));

            menu.PlacementTarget = this;
            menu.IsOpen = true;
        }

        private MenuItem MakeMenuItem(string header, bool isChecked, Action onClick)
        {
            MenuItem item = new MenuItem
            {
                Header = header,
                IsChecked = isChecked
            };
            item.Click += delegate { onClick(); };
            return item;
        }

        private bool PromptIntValue(string title, string prompt, int currentValue, int minValue, int maxValue, out int result)
        {
            result = currentValue;

            Window dlg = new Window
            {
                Title = title,
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                ShowInTaskbar = false,
                Background = new SolidColorBrush(Color.FromRgb(249, 250, 251))
            };

            StackPanel root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock
            {
                Text = prompt,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(31, 41, 55)),
                Margin = new Thickness(0, 0, 0, 10)
            });

            TextBox inputBox = new TextBox
            {
                Text = currentValue.ToString(),
                FontSize = 13,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(inputBox);

            StackPanel btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button okBtn = new Button
            {
                Content = "确定",
                Width = 72,
                Padding = new Thickness(0, 4, 0, 4),
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            Button cancelBtn = new Button
            {
                Content = "取消",
                Width = 72,
                Padding = new Thickness(0, 4, 0, 4),
                IsCancel = true
            };

            int parsed = currentValue;
            okBtn.Click += delegate
            {
                int v;
                if (!int.TryParse(inputBox.Text.Trim(), out v) || v < minValue || v > maxValue)
                {
                    MessageBox.Show(
                        string.Format("请输入 {0} 到 {1} 之间的整数。", minValue, maxValue),
                        "输入无效",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    inputBox.Focus();
                    inputBox.SelectAll();
                    return;
                }
                parsed = v;
                dlg.DialogResult = true;
            };

            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);
            dlg.Content = root;

            dlg.Loaded += delegate
            {
                inputBox.Focus();
                inputBox.SelectAll();
            };

            if (dlg.ShowDialog() == true)
            {
                result = parsed;
                return true;
            }
            return false;
        }

        private void RequestClose()
        {
            Action<PinWidgetWindow> handler = CloseRequested;
            if (handler != null) handler(this);
        }

        private void NotifyConfigChanged()
        {
            if (_isInitializing) return;
            Action<PinWidgetWindow> handler = ConfigChanged;
            if (handler != null) handler(this);
        }
    }
}

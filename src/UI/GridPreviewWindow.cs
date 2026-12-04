using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopPinWidget.Native;

namespace DesktopPinWidget.UI
{
    /// <summary>
    /// Semi-transparent desktop grid footprint indicator shown while dragging/resizing in Desktop Icon Grid mode.
    /// Uses state deduplication and atomic SetWindowPos to prevent jitter under DPI scaling.
    /// </summary>
    public class GridPreviewWindow : Window
    {
        private readonly Border _frame;
        private readonly TextBlock _label;

        private static readonly Brush ValidBg = new SolidColorBrush(Color.FromArgb(48, 56, 152, 255));
        private static readonly Brush ValidBorder = new SolidColorBrush(Color.FromArgb(210, 76, 172, 255));
        private static readonly Brush BlockedBg = new SolidColorBrush(Color.FromArgb(65, 235, 68, 68));
        private static readonly Brush BlockedBorder = new SolidColorBrush(Color.FromArgb(220, 255, 92, 92));

        private IntPtr _hwnd = IntPtr.Zero;
        private bool _hasLastState;
        private Rect _lastRect;
        private int _lastCols;
        private int _lastRows;
        private bool _lastValid;
        private bool _lastAutoShifted;

        public GridPreviewWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            IsHitTestVisible = false;

            _frame = new Border
            {
                Background = ValidBg,
                BorderBrush = ValidBorder,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6)
            };

            _label = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 3, 8, 3)
            };

            Border badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(190, 20, 26, 36)),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = _label
            };

            _frame.Child = badge;
            Content = _frame;

            SourceInitialized += delegate
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Win32Desktop.ApplyToolWindowStyle(_hwnd);
                Win32Desktop.SetClickThrough(_hwnd, true);
            };
        }

        public void ShowAt(Rect screenRect, int cols, int rows, bool isValid, bool autoShifted)
        {
            double w = Math.Max(20, screenRect.Width);
            double h = Math.Max(20, screenRect.Height);
            Rect normalized = new Rect(Math.Round(screenRect.Left), Math.Round(screenRect.Top), Math.Round(w), Math.Round(h));

            // Skip redundant layout/window moves when the snapped grid cell hasn't changed
            if (IsVisible && _hasLastState &&
                Math.Abs(_lastRect.Left - normalized.Left) < 0.5 &&
                Math.Abs(_lastRect.Top - normalized.Top) < 0.5 &&
                Math.Abs(_lastRect.Width - normalized.Width) < 0.5 &&
                Math.Abs(_lastRect.Height - normalized.Height) < 0.5 &&
                _lastCols == cols &&
                _lastRows == rows &&
                _lastValid == isValid &&
                _lastAutoShifted == autoShifted)
            {
                return;
            }

            _hasLastState = true;
            _lastRect = normalized;
            _lastCols = cols;
            _lastRows = rows;
            _lastValid = isValid;
            _lastAutoShifted = autoShifted;

            if (isValid)
            {
                _frame.Background = ValidBg;
                _frame.BorderBrush = ValidBorder;
                _label.Text = autoShifted
                    ? string.Format("自动避让占位 · 网格 {0}×{1}", cols, rows)
                    : string.Format("图标网格 {0}×{1}", cols, rows);
            }
            else
            {
                _frame.Background = BlockedBg;
                _frame.BorderBrush = BlockedBorder;
                _label.Text = "此处已有图标或图框，无可用空位";
            }

            if (!IsVisible)
            {
                Left = normalized.Left;
                Top = normalized.Top;
                Width = normalized.Width;
                Height = normalized.Height;
                Show();
            }
            else if (_hwnd != IntPtr.Zero)
            {
                double dpiX, dpiY;
                Win32Desktop.GetDpiScale(this, out dpiX, out dpiY);
                int pxX = (int)Math.Round(normalized.Left * dpiX);
                int pxY = (int)Math.Round(normalized.Top * dpiY);
                int pxW = (int)Math.Round(normalized.Width * dpiX);
                int pxH = (int)Math.Round(normalized.Height * dpiY);
                Win32Desktop.SetWindowPos(
                    _hwnd,
                    Win32Desktop.HWND_TOPMOST,
                    pxX, pxY, pxW, pxH,
                    Win32Desktop.SWP_NOACTIVATE | Win32Desktop.SWP_SHOWWINDOW);
            }
            else
            {
                Left = normalized.Left;
                Top = normalized.Top;
                Width = normalized.Width;
                Height = normalized.Height;
            }
        }

        public void HidePreview()
        {
            _hasLastState = false;
            if (IsVisible)
            {
                Hide();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace DesktopPinWidget.Native
{
    public class DesktopGridMetrics
    {
        public string MonitorDeviceName { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double CellWidth { get; set; }
        public double CellHeight { get; set; }
        public Rect WorkArea { get; set; }
        public double DpiScaleX { get; set; }
        public double DpiScaleY { get; set; }
        public HashSet<long> OccupiedCells { get; set; }

        public DesktopGridMetrics()
        {
            OccupiedCells = new HashSet<long>();
        }

        public int MaxCols
        {
            get { return Math.Max(1, (int)Math.Floor((WorkArea.Right - OriginX) / CellWidth)); }
        }

        public int MaxRows
        {
            get { return Math.Max(1, (int)Math.Floor((WorkArea.Bottom - OriginY) / CellHeight)); }
        }

        public static long PackCell(int col, int row)
        {
            return ((long)col << 32) | (uint)row;
        }

        public bool IsCellOccupied(int col, int row)
        {
            return OccupiedCells != null && OccupiedCells.Contains(PackCell(col, row));
        }

        public bool HasAnyOccupiedCell(int col, int row, int cols, int rows)
        {
            if (OccupiedCells == null || OccupiedCells.Count == 0) return false;
            for (int c = col; c < col + cols; c++)
            {
                for (int r = row; r < row + rows; r++)
                {
                    if (OccupiedCells.Contains(PackCell(c, r)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }

    public static class Win32Desktop
    {
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int WS_CHILD = 0x40000000;
        public const int WS_POPUP = unchecked((int)0x80000000);
        public const int WS_VISIBLE = 0x10000000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        public const int WM_WINDOWPOSCHANGING = 0x0046;
        public const int WM_HOTKEY = 0x0312;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int SW_SHOWNOACTIVATE = 4;

        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_NOREPEAT = 0x4000;

        private const uint GW_HWNDPREV = 3;
        private const uint GA_ROOT = 2;

        private const int LVM_GETITEMCOUNT = 0x1004;
        private const int LVM_GETITEMRECT = 0x100E;
        private const int LVM_SETITEMPOSITION = 0x100F;
        private const int LVM_GETITEMPOSITION = 0x1010;
        private const int LVM_GETITEMSPACING = 0x1033;
        private const int LVIR_BOUNDS = 0;

        private const uint SPI_ICONHORIZONTALSPACING = 0x000D;
        private const uint SPI_ICONVERTICALSPACING = 0x0018;

        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;

        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartAppName = "DesktopPinWidget";

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        private const uint RDW_INVALIDATE = 0x0001;
        private const uint RDW_ERASE = 0x0004;
        private const uint RDW_ALLCHILDREN = 0x0080;
        private const uint RDW_UPDATENOW = 0x0100;
        private const uint RDW_FRAME = 0x0400;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref int pvParam, uint fWinIni);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, uint nSize, out IntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, uint nSize, out IntPtr lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static IntPtr _cachedShellDefView = IntPtr.Zero;
        private static IntPtr _cachedDesktopRoot = IntPtr.Zero;
        private static IntPtr _cachedDesktopListView = IntPtr.Zero;

        public static IntPtr FindShellDefView()
        {
            if (_cachedShellDefView != IntPtr.Zero && IsWindow(_cachedShellDefView))
            {
                return _cachedShellDefView;
            }

            IntPtr progman = FindWindow("Progman", null);
            IntPtr defView = IntPtr.Zero;

            if (progman != IntPtr.Zero)
            {
                defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            }

            if (defView == IntPtr.Zero)
            {
                EnumWindows(delegate(IntPtr topHandle, IntPtr topParam)
                {
                    IntPtr child = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (child != IntPtr.Zero)
                    {
                        defView = child;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            _cachedShellDefView = defView;
            _cachedDesktopRoot = IntPtr.Zero;
            _cachedDesktopListView = IntPtr.Zero;
            return defView;
        }

        public static IntPtr FindDesktopRootHost()
        {
            if (_cachedDesktopRoot != IntPtr.Zero && IsWindow(_cachedDesktopRoot) &&
                _cachedShellDefView != IntPtr.Zero && IsWindow(_cachedShellDefView))
            {
                return _cachedDesktopRoot;
            }

            IntPtr defView = FindShellDefView();
            if (defView != IntPtr.Zero)
            {
                IntPtr root = GetAncestor(defView, GA_ROOT);
                if (root != IntPtr.Zero)
                {
                    _cachedDesktopRoot = root;
                    return root;
                }
            }
            IntPtr progman = FindWindow("Progman", null);
            _cachedDesktopRoot = progman;
            return progman;
        }

        public static IntPtr FindDesktopListView()
        {
            if (_cachedDesktopListView != IntPtr.Zero && IsWindow(_cachedDesktopListView))
            {
                return _cachedDesktopListView;
            }

            IntPtr defView = FindShellDefView();
            if (defView == IntPtr.Zero) return IntPtr.Zero;

            IntPtr listView = FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
            if (listView == IntPtr.Zero)
            {
                listView = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            }
            _cachedDesktopListView = listView;
            return listView;
        }

        public static void ApplyToolWindowStyle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        }

        public static void SetClickThrough(IntPtr hwnd, bool enabled)
        {
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if (enabled)
            {
                exStyle |= WS_EX_TRANSPARENT;
            }
            else
            {
                exStyle &= ~WS_EX_TRANSPARENT;
            }
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        }

        /// <summary>
        /// Gets the Z-order anchor right above the Windows desktop shell so a free-mode widget
        /// stays below normal apps but NEVER drops behind the wallpaper (Progman/WorkerW).
        /// </summary>
        public static IntPtr GetInsertAfterJustAboveDesktop(IntPtr selfHwnd)
        {
            IntPtr desktopRoot = FindDesktopRootHost();
            if (desktopRoot == IntPtr.Zero)
            {
                return HWND_NOTOPMOST;
            }

            IntPtr prev = GetWindow(desktopRoot, GW_HWNDPREV);
            if (prev == IntPtr.Zero)
            {
                return HWND_NOTOPMOST;
            }
            if (prev == selfHwnd)
            {
                // Already directly above desktop root
                return IntPtr.Zero;
            }
            return prev;
        }

        public static void SendToDesktopLayer(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr insertAfter = GetInsertAfterJustAboveDesktop(hwnd);
            if (insertAfter != IntPtr.Zero)
            {
                SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            else
            {
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            }
        }

        public static IntPtr FindWallpaperWorkerW()
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;

            // Spawn WorkerW behind desktop icons (Win10 + Win11 23H2/24H2 compatible)
            UIntPtr result;
            SendMessageTimeout(progman, 0x052C, new UIntPtr(0xD), new IntPtr(0x1), 0x0000, 1000, out result);
            SendMessageTimeout(progman, 0x052C, UIntPtr.Zero, IntPtr.Zero, 0x0000, 1000, out result);

            IntPtr workerW = IntPtr.Zero;

            // Classic Win10 / Win11: WorkerW sibling right behind the top-level window hosting SHELLDLL_DefView
            EnumWindows(delegate(IntPtr topHandle, IntPtr topParam)
            {
                IntPtr shellView = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellView != IntPtr.Zero)
                {
                    IntPtr behind = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                    if (behind != IntPtr.Zero)
                    {
                        workerW = behind;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            // Win11 24H2 fallback: WorkerW directly under Progman
            if (workerW == IntPtr.Zero)
            {
                workerW = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            }

            return workerW;
        }

        public static IntPtr AttachToDesktopIconLayer(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;
            IntPtr defView = FindShellDefView();
            if (defView == IntPtr.Zero) return IntPtr.Zero;

            if (GetParent(hwnd) != defView)
            {
                SetParent(hwnd, defView);
            }
            // Place at HWND_TOP inside SHELLDLL_DefView so SysListView32 never covers the widget
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            return defView;
        }

        /// <summary>
        /// Forces the desktop shell host (SHELLDLL_DefView / SysListView32 / WorkerW) to repaint
        /// so moving or resizing a layered child window never leaves ghost artifacts behind.
        /// </summary>
        public static void RedrawDesktopHost(IntPtr hostHwnd)
        {
            const uint flags = RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME;
            if (hostHwnd != IntPtr.Zero)
            {
                RedrawWindow(hostHwnd, IntPtr.Zero, IntPtr.Zero, flags);
            }
            IntPtr listView = FindDesktopListView();
            if (listView != IntPtr.Zero && listView != hostHwnd)
            {
                RedrawWindow(listView, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW);
            }
        }

        public static IntPtr AttachToWallpaperLayer(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;
            IntPtr workerW = FindWallpaperWorkerW();
            if (workerW == IntPtr.Zero) return IntPtr.Zero;

            if (GetParent(hwnd) != workerW)
            {
                SetParent(hwnd, workerW);
            }
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            return workerW;
        }

        public static void DetachFromDesktopIconLayer(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (GetParent(hwnd) != IntPtr.Zero)
            {
                SetParent(hwnd, IntPtr.Zero);
            }

            // Ensure top-level popup visibility is cleanly restored after detaching from SHELLDLL_DefView
            int style = GetWindowLong(hwnd, GWL_STYLE);
            style &= ~WS_CHILD;
            style |= (WS_POPUP | WS_VISIBLE);
            SetWindowLong(hwnd, GWL_STYLE, style);

            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }

        public static void GetDpiScale(Window window, out double dpiX, out double dpiY)
        {
            dpiX = 1.0;
            dpiY = 1.0;
            try
            {
                if (window != null)
                {
                    PresentationSource source = PresentationSource.FromVisual(window);
                    if (source != null && source.CompositionTarget != null)
                    {
                        Matrix m = source.CompositionTarget.TransformToDevice;
                        dpiX = m.M11;
                        dpiY = m.M22;
                        return;
                    }
                }
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                {
                    dpiX = g.DpiX / 96.0;
                    dpiY = g.DpiY / 96.0;
                }
            }
            catch
            {
                dpiX = 1.0;
                dpiY = 1.0;
            }
        }

        public class DesktopIconInfo
        {
            public int Index;
            public RECT ScreenRectPx;
        }

        public static bool AreDesktopIconsVisible()
        {
            IntPtr listView = FindDesktopListView();
            return listView != IntPtr.Zero && IsWindowVisible(listView);
        }

        /// <summary>
        /// Reads real bounding rectangles of all desktop icons from Explorer's SysListView32 (in screen pixels).
        /// Returns empty if "Show desktop icons" is disabled.
        /// </summary>
        private static List<DesktopIconInfo> ReadDesktopIconsPx(IntPtr listView)
        {
            List<DesktopIconInfo> results = new List<DesktopIconInfo>();
            if (listView == IntPtr.Zero || !IsWindowVisible(listView)) return results;

            int count = SendMessage(listView, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
            if (count <= 0 || count > 2000) return results;

            uint pid;
            GetWindowThreadProcessId(listView, out pid);
            if (pid == 0) return results;

            IntPtr hProcess = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
            if (hProcess == IntPtr.Zero) return results;

            IntPtr remoteMem = IntPtr.Zero;
            try
            {
                remoteMem = VirtualAllocEx(hProcess, IntPtr.Zero, 32, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remoteMem == IntPtr.Zero) return results;

                POINT lvOrigin = new POINT { X = 0, Y = 0 };
                ClientToScreen(listView, ref lvOrigin);

                byte[] initRectBytes = new byte[16]; // Left = LVIR_BOUNDS (0)
                byte[] readBuf = new byte[16];
                IntPtr bytesRW;

                for (int i = 0; i < count; i++)
                {
                    WriteProcessMemory(hProcess, remoteMem, initRectBytes, 16, out bytesRW);
                    IntPtr ok = SendMessage(listView, LVM_GETITEMRECT, new IntPtr(i), remoteMem);
                    if (ok != IntPtr.Zero && ReadProcessMemory(hProcess, remoteMem, readBuf, 16, out bytesRW))
                    {
                        int left = BitConverter.ToInt32(readBuf, 0) + lvOrigin.X;
                        int top = BitConverter.ToInt32(readBuf, 4) + lvOrigin.Y;
                        int right = BitConverter.ToInt32(readBuf, 8) + lvOrigin.X;
                        int bottom = BitConverter.ToInt32(readBuf, 12) + lvOrigin.Y;
                        if (right > left && bottom > top)
                        {
                            results.Add(new DesktopIconInfo
                            {
                                Index = i,
                                ScreenRectPx = new RECT { Left = left, Top = top, Right = right, Bottom = bottom }
                            });
                            continue;
                        }
                    }

                    IntPtr okPos = SendMessage(listView, LVM_GETITEMPOSITION, new IntPtr(i), remoteMem);
                    if (okPos != IntPtr.Zero && ReadProcessMemory(hProcess, remoteMem, readBuf, 8, out bytesRW))
                    {
                        int x = BitConverter.ToInt32(readBuf, 0) + lvOrigin.X;
                        int y = BitConverter.ToInt32(readBuf, 4) + lvOrigin.Y;
                        results.Add(new DesktopIconInfo
                        {
                            Index = i,
                            ScreenRectPx = new RECT { Left = x, Top = y, Right = x + 64, Bottom = y + 64 }
                        });
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (remoteMem != IntPtr.Zero)
                {
                    VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
                }
                CloseHandle(hProcess);
            }

            return results;
        }

        /// <summary>
        /// Moves any visible desktop icons overlapping the given grid block to the nearest unoccupied grid cells.
        /// </summary>
        public static int MoveOverlappingDesktopIcons(int widgetCol, int widgetRow, int widgetCols, int widgetRows, DesktopGridMetrics metrics)
        {
            IntPtr listView = FindDesktopListView();
            if (listView == IntPtr.Zero || !IsWindowVisible(listView) || metrics == null) return 0;

            List<DesktopIconInfo> icons = ReadDesktopIconsPx(listView);
            if (icons.Count == 0) return 0;

            HashSet<long> reserved = new HashSet<long>();
            for (int c = widgetCol; c < widgetCol + widgetCols; c++)
            {
                for (int r = widgetRow; r < widgetRow + widgetRows; r++)
                {
                    reserved.Add(DesktopGridMetrics.PackCell(c, r));
                }
            }

            List<DesktopIconInfo> colliding = new List<DesktopIconInfo>();
            foreach (DesktopIconInfo icon in icons)
            {
                double cxDip = ((icon.ScreenRectPx.Left + icon.ScreenRectPx.Right) * 0.5) / metrics.DpiScaleX;
                double cyDip = ((icon.ScreenRectPx.Top + icon.ScreenRectPx.Bottom) * 0.5) / metrics.DpiScaleY;
                int ic = (int)Math.Floor((cxDip - metrics.OriginX) / metrics.CellWidth);
                int ir = (int)Math.Floor((cyDip - metrics.OriginY) / metrics.CellHeight);

                if (ic >= widgetCol && ic < widgetCol + widgetCols &&
                    ir >= widgetRow && ir < widgetRow + widgetRows)
                {
                    colliding.Add(icon);
                }
                else if (ic >= 0 && ir >= 0 && ic < metrics.MaxCols && ir < metrics.MaxRows)
                {
                    reserved.Add(DesktopGridMetrics.PackCell(ic, ir));
                }
            }

            if (colliding.Count == 0) return 0;

            int movedCount = 0;
            foreach (DesktopIconInfo icon in colliding)
            {
                double cxDip = ((icon.ScreenRectPx.Left + icon.ScreenRectPx.Right) * 0.5) / metrics.DpiScaleX;
                double cyDip = ((icon.ScreenRectPx.Top + icon.ScreenRectPx.Bottom) * 0.5) / metrics.DpiScaleY;
                int origCol = (int)Math.Floor((cxDip - metrics.OriginX) / metrics.CellWidth);
                int origRow = (int)Math.Floor((cyDip - metrics.OriginY) / metrics.CellHeight);

                int bestCol = -1;
                int bestRow = -1;
                double bestDistSq = double.MaxValue;

                for (int c = 0; c < metrics.MaxCols; c++)
                {
                    for (int r = 0; r < metrics.MaxRows; r++)
                    {
                        if (reserved.Contains(DesktopGridMetrics.PackCell(c, r))) continue;
                        double dc = c - origCol;
                        double dr = r - origRow;
                        double distSq = (dc * dc) + (dr * dr);
                        if (distSq < bestDistSq)
                        {
                            bestDistSq = distSq;
                            bestCol = c;
                            bestRow = r;
                        }
                    }
                }

                if (bestCol >= 0 && bestRow >= 0)
                {
                    reserved.Add(DesktopGridMetrics.PackCell(bestCol, bestRow));

                    int screenPxX = (int)Math.Round((metrics.OriginX + (bestCol * metrics.CellWidth) + (metrics.CellWidth * 0.25)) * metrics.DpiScaleX);
                    int screenPxY = (int)Math.Round((metrics.OriginY + (bestRow * metrics.CellHeight) + (metrics.CellHeight * 0.15)) * metrics.DpiScaleY);
                    POINT clientPt = new POINT { X = screenPxX, Y = screenPxY };
                    ScreenToClient(listView, ref clientPt);

                    IntPtr lParam = new IntPtr(((clientPt.Y & 0xFFFF) << 16) | (clientPt.X & 0xFFFF));
                    SendMessage(listView, LVM_SETITEMPOSITION, new IntPtr(icon.Index), lParam);
                    movedCount++;
                }
            }

            return movedCount;
        }

        public static WinForms.Screen FindScreenByDeviceName(string deviceName)
        {
            if (!string.IsNullOrEmpty(deviceName))
            {
                foreach (WinForms.Screen scr in WinForms.Screen.AllScreens)
                {
                    if (string.Equals(scr.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        return scr;
                    }
                }
            }
            return WinForms.Screen.PrimaryScreen;
        }

        public static WinForms.Screen FindScreenFromDipPoint(Window referenceWindow, double dipX, double dipY)
        {
            double dpiX, dpiY;
            GetDpiScale(referenceWindow, out dpiX, out dpiY);
            if (dpiX <= 0) dpiX = 1.0;
            if (dpiY <= 0) dpiY = 1.0;
            int pxX = (int)Math.Round(dipX * dpiX);
            int pxY = (int)Math.Round(dipY * dpiY);
            return WinForms.Screen.FromPoint(new System.Drawing.Point(pxX, pxY));
        }

        public static Rect GetWorkAreaDipForPoint(Window referenceWindow, double dipX, double dipY)
        {
            double dpiX, dpiY;
            GetDpiScale(referenceWindow, out dpiX, out dpiY);
            if (dpiX <= 0) dpiX = 1.0;
            if (dpiY <= 0) dpiY = 1.0;
            WinForms.Screen scr = FindScreenFromDipPoint(referenceWindow, dipX, dipY);
            System.Drawing.Rectangle wa = scr.WorkingArea;
            return new Rect(wa.Left / dpiX, wa.Top / dpiY, wa.Width / dpiX, wa.Height / dpiY);
        }

        public static DesktopGridMetrics GetDesktopGridMetrics(Window referenceWindow, string monitorDeviceName, bool includeOccupiedIcons = true)
        {
            WinForms.Screen screen = FindScreenByDeviceName(monitorDeviceName);
            return GetDesktopGridMetricsForScreen(referenceWindow, screen, includeOccupiedIcons);
        }

        public static DesktopGridMetrics GetDesktopGridMetricsForScreen(Window referenceWindow, WinForms.Screen screen, bool includeOccupiedIcons = true)
        {
            if (screen == null) screen = WinForms.Screen.PrimaryScreen;

            double dpiX, dpiY;
            GetDpiScale(referenceWindow, out dpiX, out dpiY);
            if (dpiX <= 0) dpiX = 1.0;
            if (dpiY <= 0) dpiY = 1.0;

            int cellPxX = 0;
            int cellPxY = 0;

            IntPtr listView = FindDesktopListView();
            if (listView != IntPtr.Zero)
            {
                long spacing = SendMessage(listView, LVM_GETITEMSPACING, IntPtr.Zero, IntPtr.Zero).ToInt64();
                int cx = (int)(spacing & 0xFFFF);
                int cy = (int)((spacing >> 16) & 0xFFFF);
                if (cx >= 40 && cx <= 320 && cy >= 40 && cy <= 320)
                {
                    cellPxX = cx;
                    cellPxY = cy;
                }
            }

            if (cellPxX <= 0 || cellPxY <= 0)
            {
                int spiX = 0;
                int spiY = 0;
                SystemParametersInfo(SPI_ICONHORIZONTALSPACING, 0, ref spiX, 0);
                SystemParametersInfo(SPI_ICONVERTICALSPACING, 0, ref spiY, 0);
                cellPxX = (spiX >= 40 && spiX <= 320) ? spiX : (int)Math.Round(75 * dpiX);
                cellPxY = (spiY >= 40 && spiY <= 320) ? spiY : (int)Math.Round(100 * dpiY);
            }

            System.Drawing.Rectangle waPx = screen.WorkingArea;
            Rect workArea = new Rect(waPx.Left / dpiX, waPx.Top / dpiY, waPx.Width / dpiX, waPx.Height / dpiY);
            double cellW = Math.Max(48.0, cellPxX / dpiX);
            double cellH = Math.Max(48.0, cellPxY / dpiY);

            double originX = workArea.Left + 2;
            double originY = workArea.Top + 2;

            List<DesktopIconInfo> iconInfos = ReadDesktopIconsPx(listView);
            if (iconInfos.Count > 0)
            {
                foreach (DesktopIconInfo info in iconInfos)
                {
                    RECT r = info.ScreenRectPx;
                    double rx = r.Left / dpiX;
                    double ry = r.Top / dpiY;
                    if (rx >= workArea.Left - 8 && rx < workArea.Right && ry >= workArea.Top - 8 && ry < workArea.Bottom)
                    {
                        double modX = ((rx - workArea.Left) % cellW + cellW) % cellW;
                        double modY = ((ry - workArea.Top) % cellH + cellH) % cellH;
                        originX = workArea.Left + modX;
                        originY = workArea.Top + modY;
                        break;
                    }
                }
            }

            DesktopGridMetrics metrics = new DesktopGridMetrics
            {
                MonitorDeviceName = screen.DeviceName,
                OriginX = originX,
                OriginY = originY,
                CellWidth = cellW,
                CellHeight = cellH,
                WorkArea = workArea,
                DpiScaleX = dpiX,
                DpiScaleY = dpiY
            };

            if (includeOccupiedIcons && iconInfos.Count > 0)
            {
                foreach (DesktopIconInfo info in iconInfos)
                {
                    RECT r = info.ScreenRectPx;
                    double leftDip = (r.Left / dpiX) + 4;
                    double topDip = (r.Top / dpiY) + 4;
                    double rightDip = (r.Right / dpiX) - 4;
                    double bottomDip = (r.Bottom / dpiY) - 4;
                    if (rightDip < leftDip) rightDip = leftDip;
                    if (bottomDip < topDip) bottomDip = topDip;

                    int cStart = (int)Math.Floor((leftDip - originX) / cellW);
                    int cEnd = (int)Math.Floor((rightDip - originX) / cellW);
                    int rStart = (int)Math.Floor((topDip - originY) / cellH);
                    int rEnd = (int)Math.Floor((bottomDip - originY) / cellH);

                    for (int c = cStart; c <= cEnd; c++)
                    {
                        for (int row = rStart; row <= rEnd; row++)
                        {
                            if (c >= 0 && row >= 0 && c < metrics.MaxCols && row < metrics.MaxRows)
                            {
                                metrics.OccupiedCells.Add(DesktopGridMetrics.PackCell(c, row));
                            }
                        }
                    }
                }
            }

            return metrics;
        }

        public static POINT GetDesktopHostOffsetPx(IntPtr defView)
        {
            POINT pt = new POINT { X = 0, Y = 0 };
            if (defView != IntPtr.Zero)
            {
                ClientToScreen(defView, ref pt);
            }
            return pt;
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartAppName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue(AutoStartAppName, "\"" + exePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartAppName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}

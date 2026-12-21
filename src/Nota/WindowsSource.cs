using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Forms;

namespace Nota
{
    internal static class WindowsSource
    {
        internal const string AppId = "ru.yandex.desktop.music";

        internal static bool IsMusicProcess(string name)
        {
            return Matches(name, "Яндекс Музыка") || Matches(name, "YandexMusic") ||
                Matches(name, "Yandex Music") || Matches(name, AppId);
        }

        internal static bool IsMusicSession(string id)
        {
            if (String.IsNullOrEmpty(id)) return false;
            if (Matches(id, AppId) || id.StartsWith(AppId + "_", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith(AppId + "!", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Yandex.Music_", StringComparison.OrdinalIgnoreCase)) return true;

            var file = id.Substring(id.LastIndexOf('\\') + 1);
            return IsMusicProcess(file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? file.Substring(0, file.Length - 4) : file);
        }

        internal static bool IsMusicProcess(uint pid)
        {
            if (pid == 0 || pid > Int32.MaxValue) return false;
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                    return IsMusicProcess(process.ProcessName);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        private static bool Matches(string value, string expected)
        {
            return String.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
        }

        private enum WindowKind { Unknown, Tray, Minimized, Open }

        private static WindowKind ClassifyWindow(bool visible, bool iconic, string windowClass)
        {
            if (visible) return iconic ? WindowKind.Minimized : WindowKind.Open;
            // Electron hides its main window in the tray. Its notification host
            // and other invisible helper windows cannot supply player controls.
            return windowClass == "Chrome_WidgetWin_1" ? WindowKind.Tray : WindowKind.Unknown;
        }

        internal static IntPtr FindWindow()
        {
            var best = WindowKind.Unknown;
            var result = IntPtr.Zero;
            var windowClass = new System.Text.StringBuilder(64);
            EnumWindows((window, ignored) =>
            {
                if (GetWindow(window, 4) != IntPtr.Zero ||
                    (GetWindowLong(window, -20) & 0x80) != 0 || GetWindowTextLength(window) == 0)
                    return true;

                bool visible = IsWindowVisible(window);
                if (!visible && GetClassName(window, windowClass, windowClass.Capacity) == 0) return true;
                var kind = ClassifyWindow(visible, visible && IsIconic(window), visible ? null : windowClass.ToString());
                if (kind <= best) return true;

                uint pid;
                GetWindowThreadProcessId(window, out pid);
                if (!IsMusicProcess(pid)) return true;

                result = window;
                best = kind;
                return best != WindowKind.Open;
            }, IntPtr.Zero);
            return result;
        }

        internal static bool Exists(IntPtr window)
        {
            return window != IntPtr.Zero && IsWindow(window);
        }

        internal static bool IsMinimizedOrHidden(IntPtr window)
        {
            return Exists(window) && (!IsWindowVisible(window) || IsIconic(window));
        }

        internal static bool Restore(IntPtr window)
        {
            // Let OpenSource activate the app via its registered ID for tray
            // windows so Electron handles the transition back to visible.
            if (!Exists(window) || !IsWindowVisible(window)) return false;
            if (IsIconic(window)) ShowWindowAsync(window, 9);
            SetForegroundWindow(window);
            return true;
        }

        internal static void AttachSnapping(Window player)
        {
            var handle = new WindowInteropHelper(player).Handle;
            var source = HwndSource.FromHwnd(handle);
            var horizontal = new SnapAxis();
            var vertical = new SnapAxis();
            int offsetX = 0, offsetY = 0;
            bool moving = false;
            source.AddHook(delegate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                const int EnterMove = 0x0231, Moving = 0x0216, ExitMove = 0x0232;
                Rect bounds;
                if (message == EnterMove && GetWindowRect(hwnd, out bounds))
                {
                    var cursor = Cursor.Position;
                    offsetX = cursor.X - bounds.Left;
                    offsetY = cursor.Y - bounds.Top;
                    horizontal.Reset();
                    vertical.Reset();
                    moving = true;
                }
                else if (message == ExitMove) moving = false;
                else if (moving && message == Moving)
                {
                    // Track the raw pointer, so a snapped rectangle never traps the drag.
                    var cursor = Cursor.Position;
                    var area = Screen.FromPoint(cursor).WorkingArea;
                    var dpi = source.CompositionTarget.TransformToDevice;
                    bounds = (Rect)Marshal.PtrToStructure(lParam, typeof(Rect));
                    int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
                    bounds.Left = horizontal.Move(cursor.X - offsetX, area.Left, area.Right - width, dpi.M11);
                    bounds.Top = vertical.Move(cursor.Y - offsetY, area.Top, area.Bottom - height, dpi.M22);
                    bounds.Right = bounds.Left + width;
                    bounds.Bottom = bounds.Top + height;
                    Marshal.StructureToPtr(bounds, lParam, false);
                    handled = true;
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            });
        }

        internal sealed class SnapAxis
        {
            private int? held;

            internal void Reset() { held = null; }

            internal int Move(int position, int start, int end, double scale)
            {
                if ((held == start || held == end) && Math.Abs(position - held.Value) <= 21 * scale)
                    return held.Value;
                int edge = Math.Abs(position - start) < Math.Abs(position - end) ? start : end;
                held = Math.Abs(position - edge) <= 11 * scale ? (int?)edge : null;
                return held ?? position;
            }
        }

        internal static WindowPlacement DefaultPlacement(Window player, IntPtr source)
        {
            var screen = source == IntPtr.Zero
                ? Screen.PrimaryScreen
                : Screen.FromHandle(source);
            var area = screen.WorkingArea;
            var window = new WindowInteropHelper(player).Handle;
            var dpi = HwndSource.FromHwnd(window).CompositionTarget.TransformToDevice;
            return new WindowPlacement(area.Right - (int)Math.Round(13 * dpi.M11),
                area.Bottom - (int)Math.Round(13 * dpi.M22), true, true);
        }

        internal static WindowPlacement? ReadPlacement(Window player)
        {
            var window = new WindowInteropHelper(player).Handle;
            Rect bounds;
            if (!GetWindowRect(window, out bounds)) return null;
            var area = Screen.FromHandle(window).WorkingArea;
            bool right = bounds.Right + bounds.Left >= area.Right + area.Left;
            bool bottom = bounds.Bottom + bounds.Top >= area.Bottom + area.Top;
            return new WindowPlacement(right ? bounds.Right : bounds.Left,
                bottom ? bounds.Bottom : bounds.Top, right, bottom);
        }

        internal static void Position(Window player, WindowPlacement placement)
        {
            var window = new WindowInteropHelper(player).Handle;
            var area = WorkArea(placement);
            var dpi = HwndSource.FromHwnd(window).CompositionTarget.TransformToDevice;
            var width = (int)Math.Round(player.Width * dpi.M11);
            var height = (int)Math.Round(player.Height * dpi.M22);
            var left = Math.Max(area.Left, Math.Min(area.Right, placement.X)) - (placement.Right ? width : 0);
            var top = Math.Max(area.Top, Math.Min(area.Bottom, placement.Y)) - (placement.Bottom ? height : 0);
            left = Math.Max(area.Left, Math.Min(area.Right - width, left));
            top = Math.Max(area.Top, Math.Min(area.Bottom - height, top));
            const uint noSizeZOrderOrActivation = 0x0015;
            SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, noSizeZOrderOrActivation);
        }

        internal static Size AvailableSize(Window player, WindowPlacement placement)
        {
            var area = WorkArea(placement);
            var window = new WindowInteropHelper(player).Handle;
            var dpi = HwndSource.FromHwnd(window).CompositionTarget.TransformToDevice;
            var x = Math.Max(area.Left, Math.Min(area.Right, placement.X));
            var y = Math.Max(area.Top, Math.Min(area.Bottom, placement.Y));
            return new Size((placement.Right ? x - area.Left : area.Right - x) / dpi.M11,
                (placement.Bottom ? y - area.Top : area.Bottom - y) / dpi.M22);
        }

        private static System.Drawing.Rectangle WorkArea(WindowPlacement placement)
        {
            var inside = new System.Drawing.Point(
                placement.Right && placement.X > Int32.MinValue ? placement.X - 1 : placement.X,
                placement.Bottom && placement.Y > Int32.MinValue ? placement.Y - 1 : placement.Y);
            return Screen.FromPoint(inside).WorkingArea;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        internal static void PinWithoutActivation(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
                SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameters);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameters);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }

    internal struct WindowPlacement
    {
        internal readonly int X, Y;
        internal readonly bool Right, Bottom;

        internal WindowPlacement(int x, int y, bool right, bool bottom)
        {
            X = x;
            Y = y;
            Right = right;
            Bottom = bottom;
        }

        internal string Serialize()
        {
            return String.Format(CultureInfo.InvariantCulture, "{0},{1},{2}",
                X, Y, (Right ? 1 : 0) | (Bottom ? 2 : 0));
        }

        internal static WindowPlacement? Parse(string value)
        {
            var parts = value.Split(',');
            int x, y, edges;
            if (parts.Length != 3 ||
                !Int32.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) ||
                !Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y) ||
                !Int32.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out edges) ||
                edges < 0 || edges > 3) return null;
            return new WindowPlacement(x, y, (edges & 1) != 0, (edges & 2) != 0);
        }
    }

    internal sealed class Settings
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotaMiniPlayer", "settings.txt");

        internal bool Topmost = true;
        internal bool LightTheme;
        internal bool AutoShow = true;
        internal WindowPlacement? Placement;
        internal bool Expanded;
        internal Size CompactSize = new Size(278, 66);
        internal Size FullSize = new Size(388, 268);

        internal static Settings Read()
        {
            var settings = new Settings();
            try
            {
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    if (line == "LightTheme=1") settings.LightTheme = true;
                    if (line == "Topmost=0") settings.Topmost = false;
                    if (line == "AutoShow=0") settings.AutoShow = false;
                    if (line == "Expanded=1") settings.Expanded = true;
                    if (line.StartsWith("CompactSize=", StringComparison.Ordinal))
                        settings.CompactSize = ReadSize(line.Substring("CompactSize=".Length), settings.CompactSize);
                    if (line.StartsWith("FullSize=", StringComparison.Ordinal))
                        settings.FullSize = ReadSize(line.Substring("FullSize=".Length), settings.FullSize);
                    if (line.StartsWith("Placement=", StringComparison.Ordinal))
                        settings.Placement = WindowPlacement.Parse(line.Substring("Placement=".Length));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return settings;
        }

        internal void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "LightTheme=" + (LightTheme ? "1" : "0"),
                    "Topmost=" + (Topmost ? "1" : "0"),
                    "AutoShow=" + (AutoShow ? "1" : "0"),
                    "Placement=" + (Placement.HasValue ? Placement.Value.Serialize() : ""),
                    "Expanded=" + (Expanded ? "1" : "0"),
                    FormatSize("CompactSize", CompactSize),
                    FormatSize("FullSize", FullSize)
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static Size ReadSize(string value, Size fallback)
        {
            var parts = value.Split(',');
            int width, height;
            if (parts.Length != 2 || !Int32.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width) ||
                !Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height) ||
                width <= 0 || height <= 0) return fallback;
            return new Size(width, height);
        }

        private static string FormatSize(string key, Size size)
        {
            return String.Format(CultureInfo.InvariantCulture, "{0}={1:0},{2:0}", key, size.Width, size.Height);
        }
    }
}

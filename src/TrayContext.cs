using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NoCensor;

internal sealed class TrayContext : ApplicationContext
{
    private const int HotkeyPrintScreen = 1;
    private const int HotkeyCtrlShiftX = 2;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "no-censor";
    private const string SettingsKey = @"Software\no-censor";
    private const string StartupConfiguredValue = "StartupConfigured";

    private readonly NotifyIcon _tray;
    private readonly HotkeyWindow _hotkeys;
    private readonly RegisteredWaitHandle _signalWait;
    private readonly SynchronizationContext _ui;
    private readonly ToolStripMenuItem _startupItem;
    private CaptureForm? _open;

    public TrayContext(EventWaitHandle signal, bool captureNow, bool startedWithWindows)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        EnsureStartupDefault();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Capture area", null, (_, _) => StartCapture());
        menu.Items.Add(new ToolStripSeparator());
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup())
        {
            Checked = IsStartupEnabled()
        };
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Create(32),
            Text = "no-censor — PrintScreen or Ctrl+Shift+X",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) StartCapture();
        };

        _hotkeys = new HotkeyWindow(id =>
        {
            if (id is HotkeyPrintScreen or HotkeyCtrlShiftX) StartCapture();
        });
        bool prtOk = _hotkeys.Register(HotkeyPrintScreen, 0, Keys.PrintScreen);
        bool altOk = _hotkeys.Register(HotkeyCtrlShiftX, HotkeyWindow.ModControl | HotkeyWindow.ModShift, Keys.X);

        // A second launch of the exe sets this event: treat it as "capture now".
        _signalWait = ThreadPool.RegisterWaitForSingleObject(signal,
            (_, _) => _ui.Post(_ => StartCapture(), null), null, Timeout.Infinite, false);

        if (!prtOk)
        {
            string alt = altOk ? "Ctrl+Shift+X still works." : "Use the tray icon to capture.";
            _tray.ShowBalloonTip(6000, "no-censor",
                "PrintScreen is taken by another app (often Windows' own Snipping Tool setting). " + alt,
                ToolTipIcon.Info);
        }
        else if (!startedWithWindows)
        {
            _tray.ShowBalloonTip(2500, "no-censor", "Running. Press PrintScreen to capture.", ToolTipIcon.None);
        }

        if (captureNow) _ui.Post(_ => StartCapture(), null);
    }

    private void StartCapture()
    {
        if (_open is { IsDisposed: false })
        {
            _open.Activate();
            return;
        }

        Bitmap shot;
        try
        {
            shot = ScreenGrabber.CaptureVirtualScreen(out _);
        }
        catch (Exception ex)
        {
            _tray.ShowBalloonTip(4000, "no-censor", "Capture failed: " + ex.Message, ToolTipIcon.Error);
            return;
        }

        _open = new CaptureForm(shot, SystemInformation.VirtualScreen);
        _open.FormClosed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    /// <summary>
    /// Start with Windows is on by default: the first run turns it on. After that the user's
    /// choice in the tray menu is kept, and the entry follows the exe if it was moved.
    /// </summary>
    private static void EnsureStartupDefault()
    {
        try
        {
            using var settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
            if (settings.GetValue(StartupConfiguredValue) is null)
            {
                SetStartup(true);
                settings.SetValue(StartupConfiguredValue, 1, RegistryValueKind.DWord);
            }
            else if (IsStartupEnabled())
            {
                SetStartup(true); // refresh the path
            }
        }
        catch (Exception)
        {
            // No registry access: the app still works, it just will not start with Windows.
        }
    }

    private static void SetStartup(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on)
            key.SetValue(RunValue, "\"" + Application.ExecutablePath + "\" --startup");
        else
            key.DeleteValue(RunValue, false);
    }

    private void ToggleStartup()
    {
        SetStartup(!IsStartupEnabled());
        using (var settings = Registry.CurrentUser.CreateSubKey(SettingsKey))
            settings.SetValue(StartupConfiguredValue, 1, RegistryValueKind.DWord);
        _startupItem.Checked = IsStartupEnabled();
    }

    protected override void ExitThreadCore()
    {
        _signalWait.Unregister(null);
        _hotkeys.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _open?.Close();
        base.ExitThreadCore();
    }
}

/// <summary>Hidden message-only window that receives WM_HOTKEY.</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    public const int ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModNoRepeat = 0x4000;
    private const int WmHotkey = 0x0312;
    private readonly Action<int> _onHotkey;
    private readonly List<int> _ids = new();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public HotkeyWindow(Action<int> onHotkey)
    {
        _onHotkey = onHotkey;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
    }

    public bool Register(int id, int modifiers, Keys key)
    {
        bool ok = RegisterHotKey(Handle, id, modifiers | ModNoRepeat, (int)key);
        if (ok) _ids.Add(id);
        return ok;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey) _onHotkey(m.WParam.ToInt32());
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (int id in _ids) UnregisterHotKey(Handle, id);
        _ids.Clear();
        DestroyHandle();
    }
}

internal static class ScreenGrabber
{
    public static Bitmap CaptureVirtualScreen(out Rectangle bounds)
    {
        bounds = SystemInformation.VirtualScreen;
        var bmp = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }
}

internal static class AppIcon
{
    /// <summary>Draws the app mark: a dark tile with one black redaction bar and two text lines.</summary>
    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = size / 32f;
        using (var bg = new SolidBrush(Color.FromArgb(255, 245, 245, 245)))
        using (var path = RoundRect(new RectangleF(1 * s, 1 * s, 30 * s, 30 * s), 6 * s))
            g.FillPath(bg, path);
        using var line = new SolidBrush(Color.FromArgb(255, 150, 150, 150));
        g.FillRectangle(line, 6 * s, 8 * s, 20 * s, 3 * s);
        g.FillRectangle(Brushes.Black, 6 * s, 14 * s, 20 * s, 5 * s);
        g.FillRectangle(line, 6 * s, 22 * s, 13 * s, 3 * s);
        return bmp;
    }

    public static Icon Create(int size)
    {
        using var bmp = Draw(size);
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

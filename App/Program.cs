using System.Net.Http.Json;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace PowerMeterApp;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // A second launch only asks the running copy to show its window.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PowerMeterApp.Show", out var first);
        if (!first) { show.Set(); return; }
        ApplicationConfiguration.Initialize();
        var form = new MainForm(startHidden: args.Contains("--tray"));
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
        {
            try { form.BeginInvoke(form.ShowWindow); }
            catch (InvalidOperationException) { } // closing
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        Application.Run(form);
    }
}

record Now(double? CpuWatts, double? GpuWatts, double? WallWatts, string? Language);

/// <summary>Desktop window for the page served by the PowerMeter service, plus a tray icon with live watts.</summary>
class MainForm : Form
{
    const string Url = "http://localhost:5858/";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "PowerMeterApp";

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Label _status = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 12)
    };
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    readonly HttpClient _http = new() { BaseAddress = new Uri(Url), Timeout = TimeSpan.FromSeconds(5) };
    readonly NotifyIcon _tray = new();
    readonly ContextMenuStrip _menu = new();
    readonly ToolStripMenuItem _open = new(), _autoStart = new(), _exit = new();
    bool _startHidden, _exiting, _hintShown, _polling, _fa, _failed;
    IntPtr _trayHandle;

    public MainForm(bool startHidden)
    {
        _startHidden = startHidden;

        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(940, 760);
        MinimumSize = new Size(420, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Controls.Add(_status);
        _retry.Tick += (_, _) => { _retry.Stop(); _web.CoreWebView2.Navigate(Url); };
        Load += async (_, _) => await Start(); // first show only, so a tray-only start stays light

        _open.Click += (_, _) => ShowWindow();
        _autoStart.Click += (_, _) => ToggleAutoStart();
        _exit.Click += (_, _) => { _exiting = true; Close(); };
        _menu.Items.AddRange([_open, _autoStart, new ToolStripSeparator(), _exit]);

        _menu.Opening += (_, _) => _autoStart.Checked = AutoStartOn();
        _tray.ContextMenuStrip = _menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        AutoStartByDefault();
        ApplyLanguage();
        SetTray("–", _status.Text);
        _tray.Visible = true;
        _poll.Tick += async (_, _) => await Poll();
        _poll.Start();
        _ = Handle; // lets a second launch reach us while the window has never been shown
    }

    string T(string en, string fa) => _fa ? fa : en;

    void ApplyLanguage()
    {
        Text = T("PC power use", "مصرف برق سیستم");
        _open.Text = T("Open", "باز کردن");
        _autoStart.Text = T("Start with Windows", "اجرا با روشن شدن ویندوز");
        _exit.Text = T("Exit", "خروج");
        _menu.RightToLeft = _status.RightToLeft = _fa ? RightToLeft.Yes : RightToLeft.No;
        _status.Text = _failed
            ? T("The PowerMeter service is not reachable. Retrying…", "سرویس PowerMeter در دسترس نیست. دوباره تلاش می‌کنم…")
            : T("Connecting to the service…", "در حال اتصال به سرویس…");
    }

    public void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden) { _startHidden = false; value = false; }
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !_exiting)
        {
            e.Cancel = true;
            Hide();
            if (!_hintShown) _tray.ShowBalloonTip(4000, Text, T("Still running in the tray. To quit, right-click the icon and choose Exit.", "برنامه کنار ساعت باز می‌ماند. برای بستن کامل، روی آیکون راست‌کلیک و «خروج» را بزنید."), ToolTipIcon.None);
            _hintShown = true;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _poll.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        if (_trayHandle != IntPtr.Zero) DestroyIcon(_trayHandle);
        base.OnFormClosed(e);
    }

    async Task Poll()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var n = await _http.GetFromJsonAsync<Now>("api/now");
            if (IsDisposed) return;
            if (n is not null && _fa != (n.Language == "fa")) { _fa = !_fa; ApplyLanguage(); }
            if (n?.WallWatts is { } w)
                SetTray($"{Math.Min(w, 999):0}", T($"{w:0} W at the wall", $"{w:0} وات از پریز") + $"\n{T("CPU", "پردازنده")}: {Watts(n.CpuWatts)}\n{T("GPU", "گرافیک")}: {Watts(n.GpuWatts)}");
            else SetTray("–", T("Sensors unavailable", "سنسورها در دسترس نیستند"));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!IsDisposed) SetTray("–", T("PowerMeter service not reachable", "سرویس PowerMeter در دسترس نیست"));
        }
        finally { _polling = false; }
    }

    string Watts(double? v) => v is { } w ? $"{w:0} {T("W", "وات")}" : T("unknown", "نامشخص");

    void SetTray(string text, string tip)
    {
        using var bmp = TrayIcon.Render(text, SystemInformation.SmallIconSize.Width, TaskbarIsLight() ? Color.Black : Color.White);
        var old = _trayHandle;
        _trayHandle = bmp.GetHicon();
        _tray.Icon = Icon.FromHandle(_trayHandle);
        _tray.Text = tip;
        if (old != IntPtr.Zero) DestroyIcon(old); // GetHicon handles are not freed by the GC
    }

    static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is 1;
    }

    static bool AutoStartOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is not null;
    }

    /// <summary>Turns autostart on once, at the installed copy's first run. After that the menu choice stands.</summary>
    static void AutoStartByDefault()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar;
        if (!Application.ExecutablePath.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase)) return;
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\PowerMeterApp");
        if (key.GetValue("AutoStartSet") is not null) return;
        if (!AutoStartOn()) ToggleAutoStart();
        key.SetValue("AutoStartSet", 1);
    }

    static void ToggleAutoStart()
    {
        var on = AutoStartOn();
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.DeleteValue(RunName, throwOnMissingValue: false);
        else key.SetValue(RunName, $"\"{Application.ExecutablePath}\" --tray");
    }

    async Task Start()
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerMeterApp");
            await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, data));
        }
        catch (Exception e)
        {
            _status.Text = T("Could not open the window. WebView2 Runtime is missing or broken.", "پنجره باز نشد. WebView2 Runtime نصب نیست یا مشکل دارد.") + "\n" + e.Message;
            return;
        }
        _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _web.CoreWebView2.NavigationCompleted += (_, e) =>
        {
            _web.Visible = e.IsSuccess;
            _status.Visible = !e.IsSuccess;
            if (e.IsSuccess) return;
            _failed = true;
            ApplyLanguage();
            _retry.Start();
        };
        _web.CoreWebView2.Navigate(Url);
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
}
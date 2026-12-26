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

record Now(double? CpuWatts, double? GpuWatts, double? WallWatts);

/// <summary>Desktop window for the page served by the PowerMeter service, plus a tray icon with live watts.</summary>
class MainForm : Form
{
    const string Url = "http://localhost:5858/";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "PowerMeterApp";

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Label _status = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        RightToLeft = RightToLeft.Yes, Font = new Font("Segoe UI", 12), Text = "در حال اتصال به سرویس…"
    };
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };
    readonly HttpClient _http = new() { BaseAddress = new Uri(Url), Timeout = TimeSpan.FromSeconds(5) };
    readonly NotifyIcon _tray = new();
    bool _startHidden, _exiting, _hintShown, _polling;
    IntPtr _trayHandle;

    public MainForm(bool startHidden)
    {
        _startHidden = startHidden;
        Text = "مصرف برق سیستم";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(940, 760);
        MinimumSize = new Size(420, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Controls.Add(_status);
        _retry.Tick += (_, _) => { _retry.Stop(); _web.CoreWebView2.Navigate(Url); };
        Load += async (_, _) => await Start(); // first show only, so a tray-only start stays light

        var autoStart = new ToolStripMenuItem("اجرا با روشن شدن ویندوز");
        autoStart.Click += (_, _) => ToggleAutoStart();
        var menu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
        menu.Items.Add("باز کردن", null, (_, _) => ShowWindow());
        menu.Items.Add(autoStart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("خروج", null, (_, _) => { _exiting = true; Close(); });
        menu.Opening += (_, _) => autoStart.Checked = AutoStartOn();
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        SetTray("–", "در حال اتصال به سرویس…");
        _tray.Visible = true;
        _poll.Tick += async (_, _) => await Poll();
        _poll.Start();
        _ = Handle; // lets a second launch reach us while the window has never been shown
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
            if (!_hintShown) _tray.ShowBalloonTip(4000, Text, "برنامه کنار ساعت باز می‌ماند. برای بستن کامل، روی آیکون راست‌کلیک و «خروج» را بزنید.", ToolTipIcon.None);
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
            if (n?.WallWatts is { } w)
                SetTray($"{Math.Min(w, 999):0}", $"{w:0} وات از پریز\nپردازنده: {Watts(n.CpuWatts)}\nگرافیک: {Watts(n.GpuWatts)}");
            else SetTray("–", "سنسورها در دسترس نیستند");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!IsDisposed) SetTray("–", "سرویس PowerMeter در دسترس نیست");
        }
        finally { _polling = false; }
    }

    static string Watts(double? v) => v is { } w ? $"{w:0} وات" : "نامشخص";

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
            _status.Text = "پنجره باز نشد. WebView2 Runtime نصب نیست یا مشکل دارد.\n" + e.Message;
            return;
        }
        _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _web.CoreWebView2.NavigationCompleted += (_, e) =>
        {
            _web.Visible = e.IsSuccess;
            _status.Visible = !e.IsSuccess;
            if (e.IsSuccess) return;
            _status.Text = "سرویس PowerMeter در دسترس نیست. دوباره تلاش می‌کنم…";
            _retry.Start();
        };
        _web.CoreWebView2.Navigate(Url);
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
}
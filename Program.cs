using System.Globalization;
using PowerMeter;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddWindowsService(o => o.ServiceName = "PowerMeter");
builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1"; // blocks DNS rebinding
builder.WebHost.UseUrls($"http://127.0.0.1:{builder.Configuration["Port"] ?? "5858"}");

var dataDir = builder.Configuration["DataDir"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PowerMeter");
builder.Services.AddSingleton(new Store(dataDir));
builder.Services.AddSingleton<Sampler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Sampler>());

var app = builder.Build();
using var htmlReader = new StreamReader(typeof(Store).Assembly.GetManifestResourceStream("index.html")!);
var html = htmlReader.ReadToEnd();

app.MapGet("/", (Store store) => Results.Content(
    store.Settings.Persian ? html.Replace("<html lang=\"en\" dir=\"ltr\">", "<html lang=\"fa\" dir=\"rtl\">") : html,
    "text/html; charset=utf-8"));

app.MapGet("/api/now", (Sampler s, Store store) =>
{
    var cfg = store.Settings;
    var (cpu, gpu) = s.Current;
    return new
    {
        cpuWatts = cpu,
        gpuWatts = gpu,
        wallWatts = cpu is null && gpu is null ? (double?)null : cfg.WallWh(1, cpu ?? 0, gpu ?? 0),
        today = cfg.Date(DateTime.Today),
        language = cfg.Language
    };
});

app.MapGet("/api/settings", (Store store) => store.Settings);
app.MapPut("/api/settings", (Settings value, Store store) =>
{
    if (value.Error() is { } error) return Results.BadRequest(new { error });
    store.SaveSettings(value);
    return Results.Ok(value);
});

app.MapGet("/api/report", (string from, string to, Store store) =>
{
    var cfg = store.Settings;
    if (!Dates.TryParse(from, out var start) || !Dates.TryParse(to, out var end))
        return Results.BadRequest(new { error = cfg.T("Enter dates like 2026/12/26.", "تاریخ را به شکل 1405/10/05 وارد کنید.") });
    if (end < start)
        return Results.BadRequest(new { error = cfg.T("The end date is before the start date.", "تاریخ پایان قبل از تاریخ شروع است.") });
    return Results.Ok(Report.Build(store, start, end));
});

app.Run();

namespace PowerMeter
{
    /// <summary>Dates as yyyy/MM/dd: Jalali in Persian, Gregorian in English. Input may be either; the year tells them apart.</summary>
    public static class Dates
    {
        static readonly PersianCalendar Pc = new();

        public static string Format(DateTime d, bool jalali) => !jalali
            ? d.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)
            : $"{Pc.GetYear(d):0000}/{Pc.GetMonth(d):00}/{Pc.GetDayOfMonth(d):00}";

        public static bool TryParse(string text, out DateTime date)
        {
            date = default;
            // Accept Persian and Arabic digits as well as Latin ones.
            var latin = string.Concat(text.Trim().Select(c => char.IsDigit(c) ? ((int)char.GetNumericValue(c)).ToString() : c.ToString()));
            var p = latin.Split('/', '-');
            if (p.Length != 3 || !int.TryParse(p[0], out var y) || !int.TryParse(p[1], out var m) || !int.TryParse(p[2], out var d)) return false;
            if (y is not (>= 1400 and <= 1500 or >= 2020 and <= 2120)) return false;
            try { date = y > 1500 ? new DateTime(y, m, d) : Pc.ToDateTime(y, m, d, 0, 0, 0, 0); return true; }
            catch (ArgumentOutOfRangeException) { return false; }
        }
    }

    public record Tier(double? UpToKwh, double RialPerKwh);

    public record Settings
    {
        /// <summary>"en" or "fa".</summary>
        public string Language { get; init; } = "en";
        /// <summary>Motherboard, RAM, disks and fans: no sensor, so a fixed DC wattage.</summary>
        public double BaseWatts { get; init; } = 25;
        public double PsuEfficiency { get; init; } = 0.85;
        public double MonitorWatts { get; init; } = 0;
        /// <summary>Monthly use of the rest of the home; decides which tiers the PC falls in.</summary>
        public double HouseKwhPer30Days { get; init; } = 0;
        public double ExtraPercent { get; init; } = 0;
        /// <summary>Empty until the user enters the rates from their own bill.</summary>
        public Tier[] Tiers { get; init; } = [];

        internal bool Persian => Language == "fa";
        public string T(string en, string fa) => Persian ? fa : en;
        public string Date(DateTime d) => Dates.Format(d, Persian);

        // Raw sensor energy is stored; this conversion runs at report time so calibration also fixes old data.
        public double WallWh(double hours, double cpuWh, double gpuWh) =>
            (cpuWh + gpuWh + BaseWatts * hours) / PsuEfficiency + MonitorWatts * hours;

        public string? Error()
        {
            if (Language is not ("en" or "fa")) return "Language must be en or fa.";
            if (BaseWatts is < 0 or > 1000 || MonitorWatts is < 0 or > 1000) return T("Watts must be between 0 and 1000.", "وات باید بین ۰ و ۱۰۰۰ باشد.");
            if (PsuEfficiency is < 0.5 or > 1) return T("PSU efficiency must be between 50 and 100%.", "بازده پاور باید بین ۵۰ و ۱۰۰ درصد باشد.");
            if (HouseKwhPer30Days < 0 || ExtraPercent < 0) return T("Negative numbers are not allowed.", "عدد منفی قابل قبول نیست.");
            if (Tiers is null) return T("The tiers are not valid.", "پله‌ها نامعتبر است.");
            double prev = 0;
            for (var i = 0; i < Tiers.Length; i++)
            {
                if (Tiers[i].RialPerKwh < 0) return T("Rates cannot be negative.", "نرخ منفی قابل قبول نیست.");
                var last = i == Tiers.Length - 1;
                if (last != (Tiers[i].UpToKwh is null)) return T("Only the last tier's limit must be empty.", "فقط سقف پله‌ی آخر باید خالی باشد.");
                if (!last && Tiers[i].UpToKwh <= prev) return T("Tier limits must increase.", "سقف پله‌ها باید صعودی باشد.");
                prev = Tiers[i].UpToKwh ?? prev;
            }
            return null;
        }

        double Bill30(double kwh)
        {
            double sum = 0, prev = 0;
            foreach (var t in Tiers)
            {
                var top = Math.Min(kwh, t.UpToKwh ?? double.MaxValue);
                if (top <= prev) break;
                sum += (top - prev) * t.RialPerKwh;
                prev = top;
            }
            return sum * (1 + ExtraPercent / 100);
        }

        /// <summary>What the PC adds to the household bill: bill with it minus bill without it.</summary>
        public double? CostRial(double kwh, int days)
        {
            if (Tiers.Length == 0) return null;
            var months = days / 30.0;
            return (Bill30(HouseKwhPer30Days + kwh / months) - Bill30(HouseKwhPer30Days)) * months;
        }
    }

    public static class Report
    {
        public static object Build(Store store, DateTime start, DateTime end)
        {
            var cfg = store.Settings;
            var days = new SortedDictionary<DateTime, (double H, double Cpu, double Gpu)>();
            foreach (var r in store.Read(start, end.AddDays(1)))
            {
                days.TryGetValue(r.Time.Date, out var d);
                days[r.Time.Date] = (d.H + r.Seconds / 3600, d.Cpu + r.CpuWh, d.Gpu + r.GpuWh);
            }

            var hours = days.Values.Sum(d => d.H);
            var kwh = days.Values.Sum(d => cfg.WallWh(d.H, d.Cpu, d.Gpu)) / 1000;
            // Tiers are per 30 days, so only count days that were really monitored, not the future or pre-install.
            var first = store.FirstDay() ?? DateTime.Today;
            var a = start > first ? start : first;
            var b = end < DateTime.Today ? end : DateTime.Today;
            var span = Math.Max(1, (b - a).Days + 1);

            var monthly = (end - start).Days > 62;
            var buckets = days
                .GroupBy(d => monthly ? cfg.Date(d.Key)[..7] : cfg.Date(d.Key))
                .Select(g => new
                {
                    label = g.Key,
                    kwh = g.Sum(d => cfg.WallWh(d.Value.H, d.Value.Cpu, d.Value.Gpu)) / 1000,
                    hours = g.Sum(d => d.Value.H)
                });

            return new
            {
                from = cfg.Date(start),
                to = cfg.Date(end),
                kwh,
                hours,
                averageWatts = hours > 0 ? kwh * 1000 / hours : 0,
                cpuKwh = days.Values.Sum(d => d.Cpu) / 1000,
                gpuKwh = days.Values.Sum(d => d.Gpu) / 1000,
                costRial = cfg.CostRial(kwh, span),
                recordingSince = cfg.Date(first),
                startsBeforeRecording = start < first,
                buckets
            };
        }
    }
}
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

app.MapGet("/", () => Results.Content(html, "text/html; charset=utf-8"));

app.MapGet("/api/now", (Sampler s, Store store) =>
{
    var cfg = store.Settings;
    var (cpu, gpu) = s.Current;
    return new
    {
        cpuWatts = cpu,
        gpuWatts = gpu,
        wallWatts = cpu is null && gpu is null ? (double?)null : cfg.WallWh(1, cpu ?? 0, gpu ?? 0),
        today = Jalali.Format(DateTime.Today)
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
    if (!Jalali.TryParse(from, out var start) || !Jalali.TryParse(to, out var end))
        return Results.BadRequest(new { error = "تاریخ را به شکل 1405/10/05 وارد کنید." });
    if (end < start)
        return Results.BadRequest(new { error = "تاریخ پایان قبل از تاریخ شروع است." });
    return Results.Ok(Report.Build(store, start, end));
});

app.Run();

namespace PowerMeter
{
    public static class Jalali
    {
        static readonly PersianCalendar Pc = new();

        public static string Format(DateTime d) => $"{Pc.GetYear(d):0000}/{Pc.GetMonth(d):00}/{Pc.GetDayOfMonth(d):00}";

        public static bool TryParse(string text, out DateTime date)
        {
            date = default;
            // Accept Persian and Arabic digits as well as Latin ones.
            var latin = string.Concat(text.Trim().Select(c => char.IsDigit(c) ? ((int)char.GetNumericValue(c)).ToString() : c.ToString()));
            var p = latin.Split('/', '-');
            if (p.Length != 3 || !int.TryParse(p[0], out var y) || !int.TryParse(p[1], out var m) || !int.TryParse(p[2], out var d)) return false;
            if (y is < 1400 or > 1500) return false;
            try { date = Pc.ToDateTime(y, m, d, 0, 0, 0, 0); return true; }
            catch (ArgumentOutOfRangeException) { return false; }
        }
    }

    public record Tier(double? UpToKwh, double RialPerKwh);

    public record Settings
    {
        /// <summary>Motherboard, RAM, disks and fans: no sensor, so a fixed DC wattage.</summary>
        public double BaseWatts { get; init; } = 25;
        public double PsuEfficiency { get; init; } = 0.85;
        public double MonitorWatts { get; init; } = 0;
        /// <summary>Monthly use of the rest of the home; decides which tiers the PC falls in.</summary>
        public double HouseKwhPer30Days { get; init; } = 0;
        public double ExtraPercent { get; init; } = 0;
        /// <summary>Empty until the user enters the rates from their own bill.</summary>
        public Tier[] Tiers { get; init; } = [];

        // Raw sensor energy is stored; this conversion runs at report time so calibration also fixes old data.
        public double WallWh(double hours, double cpuWh, double gpuWh) =>
            (cpuWh + gpuWh + BaseWatts * hours) / PsuEfficiency + MonitorWatts * hours;

        public string? Error()
        {
            if (BaseWatts is < 0 or > 1000 || MonitorWatts is < 0 or > 1000) return "وات باید بین ۰ و ۱۰۰۰ باشد.";
            if (PsuEfficiency is < 0.5 or > 1) return "بازده پاور باید بین ۵۰ و ۱۰۰ درصد باشد.";
            if (HouseKwhPer30Days < 0 || ExtraPercent < 0) return "عدد منفی قابل قبول نیست.";
            if (Tiers is null) return "پله‌ها نامعتبر است.";
            double prev = 0;
            for (var i = 0; i < Tiers.Length; i++)
            {
                if (Tiers[i].RialPerKwh < 0) return "نرخ منفی قابل قبول نیست.";
                var last = i == Tiers.Length - 1;
                if (last != (Tiers[i].UpToKwh is null)) return "فقط سقف پله‌ی آخر باید خالی باشد.";
                if (!last && Tiers[i].UpToKwh <= prev) return "سقف پله‌ها باید صعودی باشد.";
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
                .GroupBy(d => monthly ? Jalali.Format(d.Key)[..7] : Jalali.Format(d.Key))
                .Select(g => new
                {
                    label = g.Key,
                    kwh = g.Sum(d => cfg.WallWh(d.Value.H, d.Value.Cpu, d.Value.Gpu)) / 1000,
                    hours = g.Sum(d => d.Value.H)
                });

            return new
            {
                from = Jalali.Format(start),
                to = Jalali.Format(end),
                kwh,
                hours,
                averageWatts = hours > 0 ? kwh * 1000 / hours : 0,
                cpuKwh = days.Values.Sum(d => d.Cpu) / 1000,
                gpuKwh = days.Values.Sum(d => d.Gpu) / 1000,
                costRial = cfg.CostRial(kwh, span),
                recordingSince = Jalali.Format(first),
                startsBeforeRecording = start < first,
                buckets
            };
        }
    }
}
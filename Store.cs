using System.Globalization;
using System.Text.Json;

namespace PowerMeter;

public readonly record struct Row(DateTime Time, double Seconds, double CpuWh, double GpuWh);

/// <summary>One CSV per month (unixTime,seconds,cpuWh,gpuWh), one line per minute, plus settings.json.</summary>
public class Store
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    readonly Lock _lock = new();
    readonly string _dir;
    Settings _settings;

    public Store(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
        _settings = File.Exists(SettingsPath)
            ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath), Json) ?? new()
            : new();
    }

    string SettingsPath => Path.Combine(_dir, "settings.json");
    public Settings Settings { get { lock (_lock) return _settings; } }

    public void SaveSettings(Settings value)
    {
        lock (_lock)
        {
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            File.Move(tmp, SettingsPath, overwrite: true);
            _settings = value;
        }
    }

    public void Append(Row r)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{new DateTimeOffset(r.Time).ToUnixTimeSeconds()},{r.Seconds:0.###},{r.CpuWh:0.######},{r.GpuWh:0.######}\n");
        lock (_lock) File.AppendAllText(Path.Combine(_dir, MonthKey(r.Time) + ".csv"), line);
    }

    public List<Row> Read(DateTime from, DateTime toExclusive)
    {
        var rows = new List<Row>();
        lock (_lock)
            foreach (var file in Files())
            {
                var key = Path.GetFileNameWithoutExtension(file);
                if (string.CompareOrdinal(key, MonthKey(from)) < 0 || string.CompareOrdinal(key, MonthKey(toExclusive)) > 0) continue;
                foreach (var line in File.ReadLines(file))
                    if (Parse(line) is { } r && r.Time >= from && r.Time < toExclusive) rows.Add(r);
            }
        return rows;
    }

    public DateTime? FirstDay()
    {
        lock (_lock)
            foreach (var file in Files())
                foreach (var line in File.ReadLines(file))
                    if (Parse(line) is { } r) return r.Time.Date;
        return null;
    }

    IEnumerable<string> Files() => Directory.GetFiles(_dir, "????-??.csv").Order(StringComparer.Ordinal);
    static string MonthKey(DateTime d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    // A power cut can leave a broken line; skip it rather than fail the report.
    static Row? Parse(string line)
    {
        var p = line.Split(',');
        var c = CultureInfo.InvariantCulture;
        return p.Length == 4 && long.TryParse(p[0], c, out var t) && t is > 0 and < 10_000_000_000
            && double.TryParse(p[1], c, out var s) && double.TryParse(p[2], c, out var cpu) && double.TryParse(p[3], c, out var gpu)
            ? new Row(DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime, s, cpu, gpu) : null;
    }
}
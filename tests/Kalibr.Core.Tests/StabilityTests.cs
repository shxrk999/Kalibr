using Kalibr.Core.Model;
using Kalibr.Core.Stability;

namespace Kalibr.Core.Tests;

public class StabilityAnalyzerTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 21, 0, 0);

    private static StabilityEvent Ev(string provider, int id, DateTime time, int level = 2, params (string Key, string Value)[] data) => new()
    {
        Time = time,
        Provider = provider,
        Id = id,
        Level = level,
        Data = data.ToDictionary(d => d.Key, d => d.Value),
    };

    private static StabilityEvent Kp41(DateTime time, string code, string button = "0") =>
        Ev(StabilityAnalyzer.KernelPower, 41, time, 1, ("BugcheckCode", code), ("PowerButtonTimestamp", button));

    private static StabilityReport Analyze(IEnumerable<StabilityEvent> events, IReadOnlyList<DiskHealth>? disks = null, bool x99 = false) =>
        StabilityAnalyzer.Analyze(events, disks ?? Array.Empty<DiskHealth>(), x99, Now);

    private static StabilityGroup Group(StabilityReport r, string key) => Assert.Single(r.Groups, g => g.Key == key);

    [Fact]
    public void No_events_means_clean()
    {
        StabilityReport r = Analyze(Array.Empty<StabilityEvent>());
        StabilityGroup g = Assert.Single(r.Groups);
        Assert.Equal(Severity.Ok, g.Severity);
        Assert.Equal(14, r.Days);
    }

    [Fact]
    public void Kernel_power_41_with_code_0_is_a_freeze_and_mentions_power_button()
    {
        StabilityReport r = Analyze(new[]
        {
            Kp41(Now.AddDays(-3), "0"),
            Kp41(Now.AddDays(-1), "0", button: "133000000000000000"),
        });

        StabilityGroup g = Group(r, "kp41");
        Assert.Equal(Severity.Important, g.Severity);
        Assert.Equal(2, g.Count);
        Assert.Equal(Now.AddDays(-1), g.Last);
        Assert.Contains("C-States", g.Conclusion);
        Assert.Contains("блок питания", g.Conclusion);
        Assert.Contains("кнопкой питания", g.Conclusion);
        Assert.Contains("1 из 2", g.Conclusion);
        Assert.DoesNotContain("IntelRCSetup", g.Conclusion);
    }

    [Fact]
    public void Freeze_on_x99_xeon_gets_bios_path()
    {
        StabilityGroup g = Group(Analyze(new[] { Kp41(Now.AddDays(-1), "0") }, x99: true), "kp41");
        Assert.Contains("IntelRCSetup", g.Conclusion);
        Assert.Contains("Package C State Limit", g.Conclusion);
    }

    [Fact]
    public void Events_older_than_14_days_are_ignored()
    {
        StabilityReport r = Analyze(new[] { Kp41(Now.AddDays(-15), "0") });
        Assert.DoesNotContain(r.Groups, g => g.Key == "kp41");
    }

    [Fact]
    public void Blue_screen_from_kernel_power_and_bugcheck_is_counted_once()
    {
        DateTime crash = Now.AddDays(-2);
        StabilityReport r = Analyze(new[]
        {
            Kp41(crash, "292"), // 0x124 в десятичном виде
            Ev(StabilityAnalyzer.WerSystem, 1001, crash.AddMinutes(1), 2, ("param1", "0x00000124 (0x0000000000000000, 0xffffb00b5c4f9028, 0x00000000bf800000, 0x0000000000200401)")),
            Ev(StabilityAnalyzer.WerSystem, 1001, crash.AddDays(1), 2, ("param1", "0x00000124 (0x0, 0x1, 0x2, 0x3)")),
        });

        StabilityGroup g = Group(r, "bsod-124");
        Assert.Equal(2, g.Count);
        Assert.Equal("Синий экран 0x00000124 WHEA_UNCORRECTABLE_ERROR", g.Title);
        Assert.Contains("Процессор или питание", g.Conclusion);
        Assert.DoesNotContain(r.Groups, x => x.Key == "kp41");
    }

    [Theory]
    [InlineData(0x124u, "Процессор или питание")]
    [InlineData(0x101u, "Процессор или питание")]
    [InlineData(0x116u, "Видеодрайвер")]
    [InlineData(0x117u, "Видеодрайвер")]
    [InlineData(0x119u, "Видеодрайвер")]
    [InlineData(0x10Eu, "Видеодрайвер")]
    [InlineData(0x1Au, "Память")]
    [InlineData(0x50u, "Память")]
    [InlineData(0x109u, "Память")]
    [InlineData(0x7Au, "Диск")]
    [InlineData(0xF4u, "Диск")]
    [InlineData(0xEFu, "Диск")]
    [InlineData(0x154u, "Диск")]
    [InlineData(0x133u, "прошивка SSD")]
    [InlineData(0x9Fu, "прошивка SSD")]
    [InlineData(0xD1u, "драйвер устройства или память")]
    public void Bugcheck_codes_are_explained(uint code, string expected) =>
        Assert.Contains(expected, StabilityAnalyzer.BugcheckConclusion(code));

    [Fact]
    public void Bugcheck_code_is_read_from_message_when_data_is_empty()
    {
        StabilityEvent e = Ev(StabilityAnalyzer.BugCheck, 1001, Now) with
        {
            Message = "Компьютер был перезагружен после критической ошибки. Код ошибки: 0x0000009f (0x0000000000000003, 0xffff…).",
        };
        Assert.Equal(0x9Fu, StabilityAnalyzer.BugcheckFromText(e));
    }

    [Fact]
    public void Kernel_power_code_parses_decimal_and_hex()
    {
        Assert.Equal(0x116u, StabilityAnalyzer.BugcheckCodeOf(Kp41(Now, "278")));
        Assert.Equal(0x116u, StabilityAnalyzer.BugcheckCodeOf(Kp41(Now, "0x116")));
        Assert.Equal(0u, StabilityAnalyzer.BugcheckCodeOf(Kp41(Now, "0")));
    }

    [Fact]
    public void Whea_severity_rules()
    {
        DateTime t = Now.AddDays(-1);
        StabilityReport r = Analyze(new[]
        {
            Ev(StabilityAnalyzer.Whea, 18, t, 1),
            Ev(StabilityAnalyzer.Whea, 46, t, 1),
            Ev(StabilityAnalyzer.Whea, 19, t, 3),
            Ev(StabilityAnalyzer.Whea, 47, t, 3),
            Ev(StabilityAnalyzer.Whea, 17, t, 3),
        });

        Assert.Equal(Severity.Important, Group(r, "whea-fatal").Severity);
        Assert.Equal(2, Group(r, "whea-fatal").Count);
        Assert.Equal(Severity.Desirable, Group(r, "whea-corrected").Severity);
        Assert.Equal(Severity.Info, Group(r, "whea-pcie").Severity);
    }

    [Fact]
    public void Twenty_pcie_errors_are_desirable()
    {
        var events = Enumerable.Range(0, 20).Select(i => Ev(StabilityAnalyzer.Whea, 17, Now.AddHours(-i), 3));
        Assert.Equal(Severity.Desirable, Group(Analyze(events), "whea-pcie").Severity);
    }

    [Fact]
    public void Video_driver_records_within_a_minute_are_one_crash()
    {
        DateTime t = Now.AddDays(-1);
        StabilityReport r = Analyze(new[]
        {
            Ev("Display", 4101, t, 3),
            Ev("nvlddmkm", 153, t.AddSeconds(2)),
            Ev("nvlddmkm", 14, t.AddSeconds(40)),
            Ev("nvlddmkm", 13, t.AddMinutes(30)),
            Ev("nvlddmkm", 1, t.AddMinutes(31)), // другие коды nvlddmkm — не сбой
            Ev("amdkmdag", 4000, t.AddHours(2), 3), // предупреждение AMD — не сбой
            Ev("igfx", 22, t.AddHours(3), 2),
        });

        StabilityGroup g = Group(r, "video");
        Assert.Equal(3, g.Count);
        Assert.Equal(Severity.Important, g.Severity);
        Assert.Contains("Удаление драйвера", g.Conclusion);
    }

    [Fact]
    public void Single_video_crash_is_desirable()
    {
        Assert.Equal(Severity.Desirable, Group(Analyze(new[] { Ev("Display", 4101, Now.AddHours(-1), 3) }), "video").Severity);
    }

    [Fact]
    public void Incidents_split_after_a_minute()
    {
        DateTime t = Now;
        List<DateTime> incidents = StabilityAnalyzer.Incidents(new[] { t, t.AddSeconds(59), t.AddSeconds(118), t.AddMinutes(5) });
        Assert.Equal(new[] { t, t.AddMinutes(5) }, incidents);
    }

    private static readonly DiskHealth Kingston = new() { Number = 0, Name = "KINGSTON SA400S37/480G", MediaType = "SSD", BusType = "SATA", HealthStatus = "Healthy", SizeBytes = 480103981056, WearPercent = 0, TemperatureC = 38, PowerOnHours = 7126, ReadErrors = 0, ReadErrorsUncorrected = 0 };

    [Fact]
    public void Disk_errors_on_present_disk_are_important_and_merged()
    {
        DateTime t = Now.AddDays(-1);
        var e = Enumerable.Range(0, 6).Select(_ => Ev("disk", 51, t, 3, ("0", @"\Device\Harddisk0\DR0"))).ToList();
        e.Add(Ev("disk", 7, t.AddHours(1), 2, ("0", @"\Device\Harddisk0\DR0")));

        StabilityGroup g = Group(Analyze(e, new[] { Kingston }), "disk-0");
        Assert.Equal(Severity.Important, g.Severity);
        Assert.Equal(2, g.Count);
        Assert.Contains("KINGSTON", g.Title);
        Assert.Contains("повреждённый блок", g.Conclusion);
        Assert.Contains("страничном обмене", g.Conclusion);
    }

    [Fact]
    public void Disk_errors_on_absent_disk_are_explained_as_removable()
    {
        // Шесть событий disk 51 за секунду относятся к диску 1, но подключён только диск 0.
        DateTime t = Now.AddDays(-1);
        var e = Enumerable.Range(0, 6).Select(_ => Ev("disk", 51, t, 3, ("0", @"\Device\Harddisk1\DR3")));

        StabilityGroup g = Group(Analyze(e, new[] { Kingston }), "disk-1");
        Assert.Equal(Severity.Desirable, g.Severity);
        Assert.Equal(1, g.Count);
        Assert.Contains("не подключён", g.Conclusion);
    }

    [Fact]
    public void Ntfs_55_is_important_and_delays_are_desirable()
    {
        DateTime t = Now.AddDays(-1);
        StabilityReport r = Analyze(new[]
        {
            Ev("Microsoft-Windows-Ntfs", 55, t),
            Ev("Microsoft-Windows-Ntfs", 98, t, 4), // том исправен — не ошибка
            Ev("disk", 153, t.AddHours(1), 3),
            Ev("stornvme", 129, t.AddHours(2), 3),
            Ev("iaStorAC", 129, t.AddHours(3), 3),
        });

        Assert.Equal(Severity.Important, Group(r, "ntfs").Severity);
        Assert.Equal(1, Group(r, "ntfs").Count);
        StabilityGroup delays = Group(r, "disk-delays");
        Assert.Equal(Severity.Desirable, delays.Severity);
        Assert.Equal(3, delays.Count);
    }

    [Fact]
    public void Memory_diagnostics_last_result_is_shown_even_if_older()
    {
        StabilityReport ok = Analyze(new[] { Ev(StabilityAnalyzer.MemoryDiagnostics, 1201, Now.AddDays(-40), 4) });
        Assert.Equal(Severity.Ok, Group(ok, "mdsched").Severity);
        Assert.Contains(ok.Groups, g => g.Key == "clean");

        StabilityReport bad = Analyze(new[]
        {
            Ev(StabilityAnalyzer.MemoryDiagnostics, 1201, Now.AddDays(-40), 4),
            Ev(StabilityAnalyzer.MemoryDiagnostics, 1202, Now.AddDays(-2), 2),
        });
        Assert.Equal(Severity.Important, Group(bad, "mdsched").Severity);
        Assert.DoesNotContain(bad.Groups, g => g.Key == "clean");
    }

    [Fact]
    public void Groups_are_sorted_by_severity()
    {
        StabilityReport r = Analyze(new[]
        {
            Ev(StabilityAnalyzer.Whea, 17, Now.AddHours(-1), 3),
            Kp41(Now.AddDays(-2), "0"),
            Ev("Display", 4101, Now.AddHours(-2), 3),
        });

        Assert.Equal(new[] { "kp41", "video", "whea-pcie" }, r.Groups.Select(g => g.Key));
    }

    [Fact]
    public void Healthy_ssd_verdict()
    {
        DiskVerdict v = StabilityAnalyzer.Judge(Kingston);
        Assert.Equal(Severity.Ok, v.Severity);
        Assert.Equal("Исправен", v.Summary);
        Assert.Contains("SSD · SATA · 480 ГБ", v.Facts);
        Assert.Contains("износ 0 %", v.Facts);
        Assert.Contains("38 °C", v.Facts);
        Assert.Contains("ошибок чтения нет", v.Facts);
    }

    [Theory]
    [InlineData("Unhealthy", null, 0L, null, Severity.Important)]
    [InlineData("2", null, 0L, null, Severity.Important)]
    [InlineData("Warning", null, 0L, null, Severity.Desirable)]
    [InlineData("Healthy", 95, 0L, null, Severity.Important)]
    [InlineData("Healthy", 75, 0L, null, Severity.Desirable)]
    [InlineData("Healthy", 10, 3L, null, Severity.Desirable)]
    [InlineData("Healthy", 10, 0L, true, Severity.Important)]
    public void Disk_problems(string health, int? wear, long uncorrected, bool? predict, Severity expected)
    {
        DiskHealth d = Kingston with { HealthStatus = health, WearPercent = wear, ReadErrorsUncorrected = uncorrected, PredictFailure = predict };
        Assert.Equal(expected, StabilityAnalyzer.Judge(d).Severity);
    }

    [Fact]
    public void Hot_disk_is_desirable()
    {
        Assert.Equal(Severity.Desirable, StabilityAnalyzer.Judge(Kingston with { TemperatureC = 72 }).Severity);
        Assert.Equal(Severity.Desirable, StabilityAnalyzer.Judge(Kingston with { MediaType = "HDD", TemperatureC = 56, WearPercent = null }).Severity);
    }

    [Fact]
    public void Report_text_contains_groups_and_disks()
    {
        StabilityReport r = Analyze(new[] { Kp41(Now.AddDays(-1), "0") }, new[] { Kingston });
        string text = StabilityText.Format(r);
        Assert.Contains("ПРОВЕРКА СТАБИЛЬНОСТИ", text);
        Assert.Contains("Зависание или внезапное выключение — 1 раз", text);
        Assert.Contains("Диск 0: KINGSTON SA400S37/480G — Исправен", text);
    }
}

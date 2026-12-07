using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tempo.App.Shell;

namespace Tempo.App.Widgets;

internal sealed class ClockSettings
{
    [DisplayName("Time format"), Description("A .NET date format, e.g. HH:mm, h:mm tt or HH:mm:ss")]
    public string TimeFormat { get; set; } = "HH:mm";

    [DisplayName("Show date")]
    public bool ShowDate { get; set; } = true;

    [DisplayName("Date format"), Description("e.g. ddd d MMM, dd/MM/yyyy")]
    public string DateFormat { get; set; } = "ddd d MMM";

    [DisplayName("Stack time over date")]
    public bool Stacked { get; set; }
}

internal sealed record CalendarDay(int Day, bool IsToday, bool IsCurrentMonth);

/// <summary>One page of the calendar. Ordered by date so the view knows which way to slide.</summary>
internal sealed record CalendarMonth(DateTime FirstDay, string Title, IReadOnlyList<CalendarDay> Days) : IComparable
{
    public int CompareTo(object? other) => other is CalendarMonth month ? FirstDay.CompareTo(month.FirstDay) : 1;
}

internal sealed partial class ClockWidget(WidgetContext context, ClockSettings settings) : WidgetViewModelBase(context)
{
    public ClockSettings Settings { get; } = settings;

    [ObservableProperty]
    public partial string Time { get; set; } = "";

    [ObservableProperty]
    public partial string Date { get; set; } = "";

    [ObservableProperty]
    public partial string LongDate { get; set; } = "";

    [ObservableProperty]
    public partial CalendarMonth? Month { get; set; }

    public IReadOnlyList<string> WeekdayNames { get; } = GetWeekdayNames();

    public override void Start()
    {
        // Seconds formats need a fast tick; minute formats only need to notice the minute change.
        var interval = Settings.TimeFormat.Contains('s') ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(2);
        Every(interval, Tick);
    }

    protected override void OnFlyoutOpenChanged(bool isOpen)
    {
        if (!isOpen)
            return;
        // Via null, so the calendar opens on this month rather than sliding there from wherever it was left.
        Month = null;
        Month = BuildMonth(FirstOfMonth(DateTime.Today));
    }

    [RelayCommand]
    private void PreviousMonth() => MoveMonth(-1);

    [RelayCommand]
    private void NextMonth() => MoveMonth(1);

    private void MoveMonth(int months)
    {
        if (Month is { } month)
            Month = BuildMonth(month.FirstDay.AddMonths(months));
    }

    private void Tick()
    {
        var now = DateTime.Now;
        Time = Format(now, Settings.TimeFormat, "HH:mm");
        Date = Settings.ShowDate ? Format(now, Settings.DateFormat, "ddd d MMM") : "";
        LongDate = now.ToString("D", CultureInfo.CurrentCulture);
    }

    private static CalendarMonth BuildMonth(DateTime month)
    {
        var culture = CultureInfo.CurrentCulture;
        var firstDay = culture.DateTimeFormat.FirstDayOfWeek;
        var offset = ((int)month.DayOfWeek - (int)firstDay + 7) % 7;
        var start = month.AddDays(-offset);

        var days = Enumerable.Range(0, 42).Select(i => start.AddDays(i))
            .Select(day => new CalendarDay(day.Day, day == DateTime.Today, day.Month == month.Month))
            .ToList();
        return new CalendarMonth(month, month.ToString("MMMM yyyy", culture), days);
    }

    private static string Format(DateTime value, string format, string fallback)
    {
        try
        {
            return value.ToString(string.IsNullOrWhiteSpace(format) ? fallback : format, CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            return value.ToString(fallback, CultureInfo.CurrentCulture);
        }
    }

    private static DateTime FirstOfMonth(DateTime d) => new(d.Year, d.Month, 1);

    private static IReadOnlyList<string> GetWeekdayNames()
    {
        var format = CultureInfo.CurrentCulture.DateTimeFormat;
        var first = (int)format.FirstDayOfWeek;
        return Enumerable.Range(0, 7).Select(i => format.ShortestDayNames[(first + i) % 7]).ToList();
    }
}

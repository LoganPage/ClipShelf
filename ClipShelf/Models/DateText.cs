using System;
using System.Globalization;

namespace ClipShelf;

internal static class DateText
{
    /// <summary>
    /// How a record's time reads in the list, as on the Mac: "今天 14:05", "昨天 23:50",
    /// "10月25日 09:12", or "2025年3月2日" for earlier years.
    /// </summary>
    internal static string Relative(DateTimeOffset date, DateTime? now = null)
    {
        DateTime local = date.ToLocalTime().DateTime, today = (now ?? DateTime.Now).Date;
        string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today) return "今天 " + time;
        if (local.Date == today.AddDays(-1)) return "昨天 " + time;
        return local.Year == today.Year ? $"{local.Month}月{local.Day}日 {time}" : $"{local.Year}年{local.Month}月{local.Day}日";
    }
}

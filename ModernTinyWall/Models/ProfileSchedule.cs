using System;

namespace ModernTinyWall.Models;

internal sealed record ProfileSchedule
{
    public bool Enabled { get; init; }
    public string Target { get; init; } = string.Empty;
    public int StartMinute { get; init; } = 9 * 60;
    public int EndMinute { get; init; } = 17 * 60;

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Target))
            return "Choose a stored profile for the schedule.";
        if (StartMinute is < 0 or >= 1440 || EndMinute is < 0 or >= 1440 || StartMinute == EndMinute)
            return "Choose different valid start and end times.";
        return null;
    }

    public bool Contains(DateTime localTime)
    {
        var minute = localTime.Hour * 60 + localTime.Minute;
        return StartMinute < EndMinute
            ? minute >= StartMinute && minute < EndMinute
            : minute >= StartMinute || minute < EndMinute;
    }
}

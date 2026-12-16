namespace SupervisorValidation.Services;

public static class TimeZoneHelper
{
    private static readonly TimeZoneInfo Manila = FindManilaTimeZone();

    public static DateTime ToManila(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return TimeZoneInfo.ConvertTimeFromUtc(utc, Manila);
    }

    public static DateTimeOffset ToManila(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, Manila);

    private static TimeZoneInfo FindManilaTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Singapore Standard Time");
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Singapore Standard Time");
        }
    }
}

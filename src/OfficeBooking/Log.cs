namespace OfficeBooking;

/// <summary>Log messages. They contain ids and counts only, never names, titles, notes or addresses.</summary>
internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Warning, "Could not send the booking email for bookings {BookingIds}")]
    public static partial void EmailFailed(ILogger logger, Exception exception, IReadOnlyCollection<int> bookingIds);

    [LoggerMessage(2, LogLevel.Information, "Deleted {Count} bookings older than the retention period")]
    public static partial void RetentionDeleted(ILogger logger, int count);

    [LoggerMessage(3, LogLevel.Warning, "Deleting old bookings failed")]
    public static partial void RetentionFailed(ILogger logger, Exception exception);

    [LoggerMessage(4, LogLevel.Information, "Sample data added")]
    public static partial void SampleDataAdded(ILogger logger);
}

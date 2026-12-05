namespace OfficeBooking.Scheduling;

/// <summary>
/// Tells open calendar pages that bookings of some resources changed, so that every signed-in user sees new and
/// cancelled bookings without reloading. In-process only; with several application instances, pages refresh on
/// their next navigation.
/// </summary>
public sealed class BookingEvents
{
    public event Action<IReadOnlyCollection<int>>? ResourcesChanged;

    public void Publish(IReadOnlyCollection<int> resourceIds) => ResourcesChanged?.Invoke(resourceIds);
}

/// <summary>Receives booking changes after they are saved, for example to send email confirmations.</summary>
public interface IBookingNotifier
{
    void Enqueue(BookingChange change, IReadOnlyList<int> bookingIds);
}

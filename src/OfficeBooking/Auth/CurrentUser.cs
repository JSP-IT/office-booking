using System.Security.Claims;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Auth;

public static class CurrentUser
{
    public static int Id(this ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

    public static bool IsAdmin(this ClaimsPrincipal principal) => principal.IsInRole(nameof(UserRole.Admin));

    public static Actor Actor(this ClaimsPrincipal principal) => new(principal.Id(), principal.IsAdmin());
}

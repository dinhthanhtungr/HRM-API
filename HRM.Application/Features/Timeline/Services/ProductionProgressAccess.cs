using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;

namespace HRM.Application.Features.Timeline.Services;

internal static class ProductionProgressAccess
{
    // This technical detail is restricted to Developer; parent company/record scope still applies.
    public static bool CanView(ICurrentUser user)
        => user.IsAuthenticated && user.IsInAnyRole(ApplicationRoleSets.Timeline.ProductionProgressViewers);
}

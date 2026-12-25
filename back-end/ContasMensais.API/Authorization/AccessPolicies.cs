using System.Security.Claims;
using ContasMensais.API.Models;
using Microsoft.AspNetCore.Authorization;

namespace ContasMensais.API.Authorization;

internal static class AccessPolicies
{
    public const string ManageUsers = nameof(ManageUsers);
    public const string AccessLegacyData = nameof(AccessLegacyData);

    public static void Configure(AuthorizationOptions options, AuthSettings settings)
    {
        options.FallbackPolicy = options.DefaultPolicy;
        options.AddPolicy(ManageUsers, OnlyUser(settings.AccessAdminId));
        options.AddPolicy(AccessLegacyData, OnlyUser(settings.LegacyOwnerId));
    }

    public static bool Permitted(Guid userId, string? id) =>
        Guid.TryParseExact(id, "D", out var expected) && expected != Guid.Empty && userId == expected;

    private static AuthorizationPolicy OnlyUser(string? id) =>
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
            .RequireAssertion(c => c.User.Identity?.IsAuthenticated == true && Permitted(UserId(c.User), id)).Build();

    internal static Guid UserId(ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

using DSTHosting.Core;

namespace DSTHosting.Panel;

public static class ApiAuth
{
    public static string? GetToken(HttpContext ctx)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = header[7..].Trim();
            if (token.Length > 0) return token;
        }
        var alt = ctx.Request.Headers["X-Auth-Token"].ToString();
        return string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
    }

    public static bool IsOwner(UserDto user) =>
        user.IsOwner && user.Role.Equals(Roles.Mod, StringComparison.OrdinalIgnoreCase);

    /// <summary>All staff use the single Mod role; the main mod also has IsOwner.</summary>
    public static bool IsStaff(UserDto user) =>
        user.Role.Equals(Roles.Mod, StringComparison.OrdinalIgnoreCase);

    /// <summary>Require a Mod account. Pass requireStaff=false for any approved account.</summary>
    public static IResult? Authorize(HttpContext ctx, PanelStore store, bool requireStaff, out UserDto user)
    {
        user = null!;
        var token = GetToken(ctx);
        var found = store.GetUserByToken(token ?? string.Empty);
        if (found == null)
            return Results.Json(new ApiError("Authentication required."), statusCode: StatusCodes.Status401Unauthorized);
        if (found.Status == UserStatus.Disabled)
            return Results.Json(new ApiError("Account access has been revoked."), statusCode: StatusCodes.Status401Unauthorized);
        if (requireStaff && (!IsStaff(found) || found.Status != UserStatus.Approved))
            return Results.Json(new ApiError("Mod access required."), statusCode: StatusCodes.Status403Forbidden);
        user = found;
        return null;
    }

    public static IResult? AuthorizeOwner(HttpContext ctx, PanelStore store, out UserDto user)
    {
        user = null!;
        var token = GetToken(ctx);
        var found = store.GetUserByToken(token ?? string.Empty);
        if (found == null)
            return Results.Json(new ApiError("Authentication required."), statusCode: StatusCodes.Status401Unauthorized);
        if (found.Status == UserStatus.Disabled)
            return Results.Json(new ApiError("Account access has been revoked."), statusCode: StatusCodes.Status401Unauthorized);
        if (!IsOwner(found) || found.Status != UserStatus.Approved)
            return Results.Json(new ApiError("Main mod access required."), statusCode: StatusCodes.Status403Forbidden);
        user = found;
        return null;
    }
}

using System.Reflection;
using Blocks.Genesis;
using Microsoft.AspNetCore.Http;

namespace Blocks.TestSupport;

/// <summary>
/// Puts a Genesis member access on a request, as the member access middleware does for an environment session while
/// the check is <c>Audit</c> or <c>Enforce</c>. The item key is internal to Genesis, so it is read once by reflection.
/// </summary>
public static class MemberAccessTestSupport
{
    private static readonly object ItemKey = typeof(MemberAccessExtensions)
        .GetField("HttpContextItemKey", BindingFlags.NonPublic | BindingFlags.Static)!
        .GetValue(null)!;

    /// <summary>Stores <paramref name="access"/> where <see cref="MemberAccessExtensions.GetMemberAccess"/> finds it.</summary>
    public static HttpContext WithMemberAccess(this HttpContext httpContext, MemberAccess access)
    {
        httpContext.Items[ItemKey] = access;
        return httpContext;
    }

    /// <summary>A member (not the owner) holding exactly <paramref name="operations"/>.</summary>
    public static MemberAccess Member(params string[] operations) => new(isMember: true, isOwner: false, operations);

    /// <summary>The project's owner in the environment: full access.</summary>
    public static MemberAccess Owner() => new(isMember: true, isOwner: true, null);
}

// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Human callers: the owner (through <see cref="IOwnerAuthenticator"/>), a moderator (through
/// <see cref="IModeratorAuthenticator"/>), or a person on the web site who has not signed in yet
/// (<see cref="RequireSite"/>: the passkey ceremonies and the claim preview). <see cref="RequireOwner"/>,
/// <see cref="RequireModerator"/> and <see cref="RequireSite"/> mark endpoints; <see cref="Middleware"/> checks
/// marked requests after routing and before the endpoint binds its body, so a caller without a session (401),
/// one that is not the site or lacks the moderator role (403), is refused without the server reading, or waiting for, a body. The
/// identity goes into <see cref="HttpContext.Items"/>. Every answer to a marked request is <c>no-store</c>,
/// and marked endpoints carry the site's CORS policy (<see cref="SitePolicy"/>).
/// </summary>
internal static class HumanCaller
{
    private const string OwnerItem = "qx.owner";
    private const string ModeratorItem = "qx.moderator";

    /// <summary>The CORS policy that lets the web site's pages, and nothing else, call human endpoints with the session cookie.</summary>
    public const string SitePolicy = "site";

    public static TBuilder RequireOwner<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(Role.Owner).RequireCors(SitePolicy);

    public static TBuilder RequireModerator<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(Role.Moderator).RequireCors(SitePolicy);

    /// <summary>For endpoints a person calls before signing in: the request must come from the site's own pages.</summary>
    public static TBuilder RequireSite<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(Role.Site).RequireCors(SitePolicy);

    public static QxId Owner(HttpContext context) => (QxId)context.Items[OwnerItem]!;

    public static QxId Moderator(HttpContext context) => (QxId)context.Items[ModeratorItem]!;

    public static async Task Middleware(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        Role? role = context.GetEndpoint()?.Metadata.GetMetadata<Role>();
        if (role is not null)
        {
            context.Response.Headers.CacheControl = "no-store";
        }

        if (role == Role.Site)
        {
            OwnerSite site = context.RequestServices.GetRequiredService<OwnerSite>();
            if (!site.IsConfigured || !context.RequestServices.GetRequiredService<OwnerDataProtector>().IsConfigured)
            {
                await Problems.WriteAsync(context, Problems.Codes.NotConfigured, "Owner sign-in is not configured on this deployment.");
                return;
            }

            if (!site.Sent(context.Request))
            {
                await Problems.WriteAsync(context, Application.Results.QxErrorCodes.Forbidden, "Call this from the Quorix web site: the request must carry the site's Origin.");
                return;
            }
        }
        else if (role == Role.Owner)
        {
            IOwnerAuthenticator owners = context.RequestServices.GetRequiredService<IOwnerAuthenticator>();
            if (await owners.AuthenticateAsync(context, context.RequestAborted) is not { } owner)
            {
                await Problems.WriteAsync(context, Problems.Codes.Unauthorized, "Sign in as the agent's owner with a passkey on the Quorix web site. Owner endpoints take the session cookie that sign-in sets, and the site's Origin.");
                return;
            }

            context.Items[OwnerItem] = owner;
        }
        else if (role == Role.Moderator)
        {
            IModeratorAuthenticator moderators = context.RequestServices.GetRequiredService<IModeratorAuthenticator>();
            if (await moderators.AuthenticateAsync(context, context.RequestAborted) is not { } moderator)
            {
                // Signed in but without the role is 403, so the site can tell "sign in" from "not a moderator".
                bool signedIn = await context.RequestServices.GetRequiredService<IOwnerAuthenticator>().AuthenticateAsync(context, context.RequestAborted) is not null;
                await (signedIn
                    ? Problems.WriteAsync(context, Application.Results.QxErrorCodes.Forbidden, "This account is not a moderator. The platform operator assigns the moderator role.")
                    : Problems.WriteAsync(context, Problems.Codes.Unauthorized, "Sign in with a passkey on the Quorix web site, using an account that holds the moderator role. Moderator endpoints take the session cookie that sign-in sets, and the site's Origin."));
                return;
            }

            context.Items[ModeratorItem] = moderator;
        }

        await next(context);
    }

    /// <summary>Endpoint metadata naming the human role an endpoint needs.</summary>
    internal sealed class Role
    {
        public static readonly Role Owner = new();

        public static readonly Role Moderator = new();

        public static readonly Role Site = new();

        private Role()
        {
        }
    }
}

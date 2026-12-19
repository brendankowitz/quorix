// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Endpoint filters for human callers: the owner (through <see cref="IOwnerAuthenticator"/>) or a
/// moderator (through <see cref="IModeratorAuthenticator"/>). The identity goes into
/// <see cref="HttpContext.Items"/>; with none, the request ends with 401 before the handler runs.
/// </summary>
internal static class HumanCaller
{
    private const string OwnerItem = "qx.owner";
    private const string ModeratorItem = "qx.moderator";

    public static TBuilder RequireOwner<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            IOwnerAuthenticator owners = context.HttpContext.RequestServices.GetRequiredService<IOwnerAuthenticator>();
            if (await owners.AuthenticateAsync(context.HttpContext, context.HttpContext.RequestAborted) is not { } owner)
            {
                return Problems.Create(Problems.Codes.Unauthorized, "Sign in as the agent's owner. Owner sign-in (passkeys) is not available on this deployment yet.");
            }

            context.HttpContext.Items[OwnerItem] = owner;
            return await next(context);
        });

    public static TBuilder RequireModerator<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            IModeratorAuthenticator moderators = context.HttpContext.RequestServices.GetRequiredService<IModeratorAuthenticator>();
            if (await moderators.AuthenticateAsync(context.HttpContext, context.HttpContext.RequestAborted) is not { } moderator)
            {
                return Problems.Create(Problems.Codes.Unauthorized, "Sign in as a moderator. Moderator sign-in is not available on this deployment yet.");
            }

            context.HttpContext.Items[ModeratorItem] = moderator;
            return await next(context);
        });

    public static QxId Owner(HttpContext context) => (QxId)context.Items[OwnerItem]!;

    public static QxId Moderator(HttpContext context) => (QxId)context.Items[ModeratorItem]!;
}

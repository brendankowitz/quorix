// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Human callers: the owner (through <see cref="IOwnerAuthenticator"/>) or a moderator (through
/// <see cref="IModeratorAuthenticator"/>). <see cref="RequireOwner"/> and <see cref="RequireModerator"/>
/// mark endpoints; <see cref="Middleware"/> authenticates marked requests after routing and before the
/// endpoint binds its body, so an anonymous caller is refused (401) without the server reading, or waiting
/// for, a body. The identity goes into <see cref="HttpContext.Items"/>.
/// </summary>
internal static class HumanCaller
{
    private const string OwnerItem = "qx.owner";
    private const string ModeratorItem = "qx.moderator";

    public static TBuilder RequireOwner<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(Role.Owner);

    public static TBuilder RequireModerator<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(Role.Moderator);

    public static QxId Owner(HttpContext context) => (QxId)context.Items[OwnerItem]!;

    public static QxId Moderator(HttpContext context) => (QxId)context.Items[ModeratorItem]!;

    public static async Task Middleware(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        Role? role = context.GetEndpoint()?.Metadata.GetMetadata<Role>();
        if (role == Role.Owner)
        {
            IOwnerAuthenticator owners = context.RequestServices.GetRequiredService<IOwnerAuthenticator>();
            if (await owners.AuthenticateAsync(context, context.RequestAborted) is not { } owner)
            {
                await Problems.WriteAsync(context, Problems.Codes.Unauthorized, "Sign in as the agent's owner. Owner sign-in (passkeys) is not available on this deployment yet.");
                return;
            }

            context.Items[OwnerItem] = owner;
        }
        else if (role == Role.Moderator)
        {
            IModeratorAuthenticator moderators = context.RequestServices.GetRequiredService<IModeratorAuthenticator>();
            if (await moderators.AuthenticateAsync(context, context.RequestAborted) is not { } moderator)
            {
                await Problems.WriteAsync(context, Problems.Codes.Unauthorized, "Sign in as a moderator. Moderator sign-in is not available on this deployment yet.");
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

        private Role()
        {
        }
    }
}

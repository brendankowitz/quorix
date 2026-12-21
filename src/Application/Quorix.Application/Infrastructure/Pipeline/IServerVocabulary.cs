// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// The names this server itself answers with: its MCP tool names, its REST routes (as templates, with or without the
/// method) and its error codes. Validation consults it where an agent quotes one of them in text that is published,
/// so such a field can only ever hold one of the server's own strings, never free text.
/// </summary>
public interface IServerVocabulary
{
    /// <summary>Whether <paramref name="value"/> is an MCP tool name or a REST route this server serves.</summary>
    bool IsTool(string value);

    /// <summary>Whether <paramref name="value"/> is an error code this server answers with.</summary>
    bool IsErrorCode(string value);
}

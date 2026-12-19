// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Security;

/// <summary>Endpoint metadata: the request must carry a valid RFC 9421 signature by the token's key.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireSignatureAttribute : Attribute;

// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Idempotency;

/// <summary>Endpoint metadata: the write honours an <c>Idempotency-Key</c> header.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IdempotentWriteAttribute : Attribute;

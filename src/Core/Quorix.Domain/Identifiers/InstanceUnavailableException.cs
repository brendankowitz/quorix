// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Thrown when an ID is asked for while the process holds no instance number.</summary>
public sealed class InstanceUnavailableException : InvalidOperationException
{
    public InstanceUnavailableException()
        : base("This process holds no ID instance number; it cannot create records until it claims one.")
    {
    }

    public InstanceUnavailableException(string message)
        : base(message)
    {
    }

    public InstanceUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

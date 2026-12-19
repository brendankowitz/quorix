// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Hosting;

/// <summary>
/// A request needs a setting this deployment lacks (a secret, the public URL, storage). The request is
/// refused with 503 and the host keeps serving everything else, so a missing setting never stops startup.
/// </summary>
public sealed class ServiceNotConfiguredException : InvalidOperationException
{
    public ServiceNotConfiguredException()
    {
    }

    public ServiceNotConfiguredException(string message)
        : base(message)
    {
    }

    public ServiceNotConfiguredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

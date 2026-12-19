// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>Turns a queue message body into the text stored on the queue and back.</summary>
public interface IQueueMessageCodec<T>
{
    string Encode(T message);

    /// <exception cref="InvalidDataException">The text is not a message of this type.</exception>
    T Decode(string text);
}

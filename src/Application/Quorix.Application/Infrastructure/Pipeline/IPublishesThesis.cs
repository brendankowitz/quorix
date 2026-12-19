// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>A write that publishes a thesis version; blocked while a retrospective is more than 14 days overdue (INV-14).</summary>
public interface IPublishesThesis : IAgentWrite;

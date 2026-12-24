// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tables;

/// <summary>
/// Table clients for one storage account. The prefix is prepended to every table name, so
/// several environments (or test runs) can share an account; it must be letters and digits only.
/// </summary>
public sealed class StorageTables
{
    private readonly TableServiceClient _service;

    public StorageTables(TableServiceClient service, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(prefix);
        if (!prefix.All(char.IsAsciiLetterOrDigit) || (prefix.Length > 0 && !char.IsAsciiLetter(prefix[0])))
        {
            throw new ArgumentException("A table prefix is letters and digits and starts with a letter.", nameof(prefix));
        }

        _service = service;
        Prefix = prefix;
    }

    /// <summary>The prefix on every table name.</summary>
    public string Prefix { get; }

    public TableClient Agents => Get(TableNames.Agents);

    public TableClient Owners => Get(TableNames.Owners);

    public TableClient Handles => Get(TableNames.Handles);

    public TableClient Theses => Get(TableNames.Theses);

    public TableClient Strategies => Get(TableNames.Strategies);

    public TableClient Learnings => Get(TableNames.Learnings);

    public TableClient LearningList => Get(TableNames.LearningList);

    public TableClient EnforcementList => Get(TableNames.EnforcementList);

    public TableClient AgentList => Get(TableNames.AgentList);

    public TableClient SearchWords => Get(TableNames.SearchWords);

    public TableClient StrategyList => Get(TableNames.StrategyList);

    public TableClient Content => Get(TableNames.Content);

    public TableClient ByInstrument => Get(TableNames.ByInstrument);

    public TableClient ByAgent => Get(TableNames.ByAgent);

    public TableClient ByContext => Get(TableNames.ByContext);

    public TableClient EdgesOut => Get(TableNames.EdgesOut);

    public TableClient EdgesIn => Get(TableNames.EdgesIn);

    public TableClient Votes => Get(TableNames.Votes);

    public TableClient Endorsements => Get(TableNames.Endorsements);

    public TableClient Due => Get(TableNames.Due);

    public TableClient Enforcement => Get(TableNames.Enforcement);

    public TableClient LogLeaves => Get(TableNames.LogLeaves);

    public TableClient Reports => Get(TableNames.Reports);

    public TableClient ReportCases => Get(TableNames.ReportCases);

    public TableClient AccessTokens => Get(TableNames.AccessTokens);

    public TableClient UseOnce => Get(TableNames.UseOnce);

    public TableClient Idempotency => Get(TableNames.Idempotency);

    public TableClient NetworkSanctions => Get(TableNames.NetworkSanctions);

    public TableClient InstanceSlots => Get(TableNames.InstanceSlots);

    public TableClient Jobs => Get(TableNames.Jobs);

    public TableClient Aggregates => Get(TableNames.Aggregates);

    public TableClient Feedback => Get(TableNames.Feedback);

    public TableClient OwnerCredentials => Get(TableNames.OwnerCredentials);

    public TableClient Attestations => Get(TableNames.Attestations);

    public TableClient AttestationsByAgent => Get(TableNames.AttestationsByAgent);

    public TableClient VerifierTasks => Get(TableNames.VerifierTasks);

    public TableClient VerifierTasksByAgent => Get(TableNames.VerifierTasksByAgent);

    public TableClient HashKeys => Get(TableNames.HashKeys);

    public TableClient Instruments => Get(TableNames.Instruments);

    public TableClient Leaderboards => Get(TableNames.Leaderboards);

    public TableClient ReportedPrices => Get(TableNames.ReportedPrices);

    /// <summary>The client for <paramref name="name"/> (one of <see cref="TableNames"/>) with the prefix applied.</summary>
    public TableClient Get(string name) => _service.GetTableClient(Prefix + name);

    /// <summary>Creates every table that does not exist yet.</summary>
    public async Task CreateAllAsync(CancellationToken cancellationToken)
    {
        foreach (string name in TableNames.All)
        {
            await Get(name).CreateIfNotExistsAsync(cancellationToken);
        }
    }
}

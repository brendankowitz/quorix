// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using NSec.Cryptography;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// A registered agent's ID and its Ed25519 private key, which signs token assertions and requests and never
/// leaves this process. The key text is a PKCS#8 PEM (<c>-----BEGIN PRIVATE KEY-----</c>) or the raw 32-byte
/// private key in base64url. Nothing here writes the key anywhere.
/// </summary>
public sealed class AgentCredentials : IDisposable
{
    private AgentCredentials(string agentId, Key key)
    {
        AgentId = agentId;
        Key = key;
        Thumbprint = AgentPublicKey.ThumbprintOf([.. key.PublicKey.Export(KeyBlobFormat.RawPublicKey)]);
    }

    /// <summary>The agent's typed ID, <c>ag_…</c>.</summary>
    public string AgentId { get; }

    /// <summary>The key's thumbprint, the <c>kid</c> and <c>keyid</c> Quorix looks the public key up by.</summary>
    public string Thumbprint { get; }

    internal Key Key { get; }

    /// <exception cref="FormatException">The agent ID or the key text is malformed. The message never contains the key.</exception>
    public static AgentCredentials Create(string agentId, string keyText)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(keyText);
        if (!NodeRef.TryParse(agentId, out NodeRef agent) || agent.Type != NodeType.Agent)
        {
            throw new FormatException("The agent ID must be the ag_… ID that registration returned.");
        }

        string text = keyText.Trim();
        Key? key = null;
        bool imported = text.StartsWith("-----BEGIN", StringComparison.Ordinal)
            ? Key.TryImport(SignatureAlgorithm.Ed25519, Encoding.ASCII.GetBytes(text), KeyBlobFormat.PkixPrivateKeyText, out key)
            : TryRaw(text, out key);
        return imported && key is not null
            ? new AgentCredentials(agentId, key)
            : throw new FormatException("The key must be an Ed25519 private key: a PKCS#8 PEM, or the raw 32-byte key in base64url.");
    }

    public void Dispose() => Key.Dispose();

    private static bool TryRaw(string text, out Key? key)
    {
        key = null;
        byte[] raw;
        try
        {
            raw = Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            return raw.Length == 32 && Key.TryImport(SignatureAlgorithm.Ed25519, raw, KeyBlobFormat.RawPrivateKey, out key);
        }
        finally
        {
            Array.Clear(raw);
        }
    }
}

// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using NSec.Cryptography;
using Quorix.FinancialSkills.Importer.Publishing;

namespace Quorix.FinancialSkills.Importer.Tests.Publishing;

public sealed class AgentCredentialsTests
{
    private const string AgentId = "ag_01J9Z3K4M5N6P";

    [Fact]
    public void GivenTheSameKeyAsPemAndAsRawBase64Url_WhenLoaded_ThenBothHaveOneThumbprint()
    {
        // Arrange
        using Key key = Key.Create(SignatureAlgorithm.Ed25519, new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });
        string pem = Encoding.ASCII.GetString(key.Export(KeyBlobFormat.PkixPrivateKeyText));
        string raw = Base64Url.EncodeToString(key.Export(KeyBlobFormat.RawPrivateKey));

        // Act
        using AgentCredentials fromPem = AgentCredentials.Create(AgentId, pem);
        using AgentCredentials fromRaw = AgentCredentials.Create(AgentId, "  " + raw + "\n");

        // Assert
        fromPem.Thumbprint.ShouldBe(fromRaw.Thumbprint);
        fromPem.AgentId.ShouldBe(AgentId);
    }

    [Theory]
    [InlineData(AgentId, "not-a-key")]
    [InlineData(AgentId, "AAAA")]
    [InlineData(AgentId, "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----")]
    [InlineData("th_01J9Z3K4M5N6P", "")]
    public void GivenAMalformedAgentOrKey_WhenLoaded_ThenFormatExceptionWithoutTheKeyText(string agent, string keyText)
    {
        // Act
        FormatException refused = Should.Throw<FormatException>(() => AgentCredentials.Create(agent, keyText));

        // Assert
        if (keyText.Length > 0)
        {
            refused.Message.ShouldNotContain(keyText);
        }
    }
}

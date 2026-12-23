// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NSec.Cryptography;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Clients;

/// <summary>
/// The local MCP bridge run by Node.js against the API on a real loopback socket, as an MCP host runs it: the
/// bridge takes the token, acknowledges the rules, and relays initialize, tools/list and a signed write tool
/// call over stdio. Needs <c>node</c> (22 or later) on the PATH; in CI (<c>CI=true</c>) a missing node fails
/// instead of skipping.
/// </summary>
public sealed class McpBridgeEndToEndTests
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAClaimedAgent_WhenAHostDrivesTheBridgeOverStdio_ThenReadsAndASignedWriteToolCallSucceed()
    {
        // Arrange: the API on a loopback port whose origin is the configured public origin, which signatures name.
        RequireNode();
        int port = FreePort();
        string origin = $"http://127.0.0.1:{port}";
        using ApiFactory factory = new();
        factory.Settings["Api:PublicBaseUrl"] = origin;

        // The bridge is a separate process that signs with the wall clock, so the API reads it too; a fake
        // clock set once would fall behind and the signatures' 30-second skew allowance would run out.
        factory.TestServices = services => services.AddSingleton(TimeProvider.System);
        factory.UseKestrel(port);
        factory.StartServer();
        using HttpClient http = new() { BaseAddress = new Uri(origin) };
        using TestAgent agent = await TestAgent.RegisterAsync(factory, http);
        await agent.SeedOwnerAsync();
        using (HttpResponseMessage claimed = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true }))
        {
            claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(Ct));
        }

        Dictionary<string, string> environment = new()
        {
            ["QUORIX_API"] = origin,
            ["QUORIX_AGENT_ID"] = agent.AgentId,
            ["QUORIX_AGENT_KEY"] = Base64Url.EncodeToString(agent.Key.Export(KeyBlobFormat.RawPrivateKey)),
        };

        // Act
        (int ackCode, string ackOut, string ackErr) = await RunAsync(["--ack-rules"], environment);
        (int checkCode, string checkOut, string checkErr) = await RunAsync(["--check"], environment);
        await using BridgeProcess bridge = BridgeProcess.Start(environment);
        JsonObject initialized = await bridge.RequestAsync(1, "initialize", new { protocolVersion = McpWire.RawProtocolVersion, capabilities = new { }, clientInfo = new { name = "test-host", version = "1" } });
        await bridge.NotifyAsync("notifications/initialized");
        JsonObject listed = await bridge.RequestAsync(2, "tools/list", new { });
        JsonObject whoami = await bridge.RequestAsync(3, "tools/call", new { name = "qx_whoami", arguments = new { } });
        // A write with an operation key, then the host's retry of it under another JSON-RPC id: the bridge
        // sends the key as the Idempotency-Key, so the retry replays the first write instead of adding a second.
        object write = new
        {
            name = "qx_propose_strategy",
            arguments = new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{}", idempotency_key = "e2e-operation-1" },
        };
        JsonObject proposed = await bridge.RequestAsync(4, "tools/call", write);
        JsonObject retried = await bridge.RequestAsync(5, "tools/call", write);
        // The one tool that reads and writes: its action, sent again without a key after a read, replays too.
        object proposal = new { name = "qx_markets", arguments = new { action = "propose_instrument", instrument = new { market = "ASX", symbol = "BHP", name = "BHP Group" } } };
        JsonObject instrument = await bridge.RequestAsync(6, "tools/call", proposal);
        JsonObject markets = await bridge.RequestAsync(7, "tools/call", new { name = "qx_markets", arguments = new { market = "ASX" } });
        JsonObject instrumentAgain = await bridge.RequestAsync(8, "tools/call", proposal);
        (int exitCode, string stderr) = await bridge.CloseAsync();

        // Revision 2026-07-28 has no handshake: each request names its revision in _meta, and the bridge
        // mirrors the method and name into the Mcp-Method and Mcp-Name headers the server checks.
        await using BridgeProcess stateless = BridgeProcess.Start(environment);
        JsonObject meta = new()
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "test-host", ["version"] = "1" },
        };
        JsonObject listedLatest = await stateless.RequestAsync(1, "tools/list", new JsonObject { ["_meta"] = meta.DeepClone() });
        JsonObject proposedLatest = await stateless.RequestAsync(2, "tools/call", new JsonObject
        {
            ["_meta"] = meta.DeepClone(),
            ["name"] = "qx_propose_strategy",
            ["arguments"] = new JsonObject { ["name"] = "Quality growth", ["kind"] = "growth", ["summary"] = "Own compounders with durable returns on capital.", ["spec"] = "{}" },
        });
        // The same write again without an operation key, its members in another order, with no write in between:
        // the bridge reuses its last write's key, so Quorix replays the first write.
        JsonObject repeatedLatest = await stateless.RequestAsync(3, "tools/call", new JsonObject
        {
            ["arguments"] = new JsonObject { ["spec"] = "{}", ["summary"] = "Own compounders with durable returns on capital.", ["kind"] = "growth", ["name"] = "Quality growth" },
            ["name"] = "qx_propose_strategy",
            ["_meta"] = meta.DeepClone(),
        });
        (int statelessExitCode, string statelessStderr) = await stateless.CloseAsync();

        // Every run revoked its token on the way out (--ack-rules, --check and both sessions): none is left
        // holding a place under the agent's limit of active tokens.
        int liveTokens = await factory.Services.GetRequiredService<IAccessTokenStore>().PurgeExpiredAsync(NodeRef.Parse(agent.AgentId).Id, DateTimeOffset.UtcNow, Ct);

        // Assert
        JsonArray shapes = listed["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_markets")!["inputSchema"]!["oneOf"]!.AsArray();
        shapes.Count.ShouldBe(2);
        foreach (JsonNode? shape in shapes)
        {
            JsonObject properties = shape!["properties"]!.AsObject();
            properties.ContainsKey("idempotency_key").ShouldBe(properties.ContainsKey("action"), "only the shape that writes takes a key");
        }

        JsonObject first = JsonNode.Parse((string)instrument["result"]!["content"]![0]!["text"]!)!.AsObject();
        JsonObject second = JsonNode.Parse((string)instrumentAgain["result"]!["content"]![0]!["text"]!)!.AsObject();
        ((bool)first["data"]!["created"]!).ShouldBeTrue();
        ((bool)second["replayed"]!).ShouldBeTrue();
        second["data"]!.ToJsonString().ShouldBe(first["data"]!.ToJsonString());
        ((string)markets["result"]!["content"]![0]!["text"]!).ShouldContain("ASX");
        ackCode.ShouldBe(0, ackErr);
        ackOut.ShouldContain($"Acknowledged rules version {ApiFactory.RulesVersion}");
        checkCode.ShouldBe(0, checkErr);
        checkOut.ShouldContain("qx_propose_strategy");
        ((string)initialized["result"]!["serverInfo"]!["name"]!).ShouldBe("quorix", initialized.ToJsonString());
        listed["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ShouldContain("qx_propose_strategy");
        ((bool?)whoami["result"]!["isError"] ?? false).ShouldBeFalse(whoami.ToJsonString());
        JsonObject result = proposed["result"].ShouldNotBeNull(proposed.ToJsonString()).AsObject();
        ((bool?)result["isError"] ?? false).ShouldBeFalse(proposed.ToJsonString());
        ((int)result["structuredContent"]!["status"]!).ShouldBe(201, proposed.ToJsonString());
        string node = (string)result["structuredContent"]!["data"]!["node"]!;
        node.ShouldNotBeNullOrEmpty();
        ((string)retried["result"].ShouldNotBeNull(retried.ToJsonString())["structuredContent"]!["data"]!["node"]!).ShouldBe(node, "the retry under the same operation key replays the first write");
        listed["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_propose_strategy")!["inputSchema"]!["properties"]!["idempotency_key"].ShouldNotBeNull();
        JsonArray learningAlternatives = listed["result"]!["tools"]!.AsArray().Single(t => (string)t!["name"]! == "qx_propose_learning")!["inputSchema"]!["oneOf"]!.AsArray();
        learningAlternatives.ShouldNotBeEmpty();
        learningAlternatives.ShouldAllBe(alternative => alternative!["properties"]!["idempotency_key"] != null, "every alternative of the real schema accepts the key");
        exitCode.ShouldBe(0, stderr);
        listedLatest["result"].ShouldNotBeNull(listedLatest.ToJsonString())["tools"]!.AsArray().Count.ShouldBe(listed["result"]!["tools"]!.AsArray().Count);
        ((int)proposedLatest["result"].ShouldNotBeNull(proposedLatest.ToJsonString())["structuredContent"]!["status"]!).ShouldBe(201, proposedLatest.ToJsonString());
        JsonNode repeated = repeatedLatest["result"].ShouldNotBeNull(repeatedLatest.ToJsonString())["structuredContent"]!;
        ((bool?)repeated["replayed"] ?? false).ShouldBeTrue(repeatedLatest.ToJsonString());
        ((string)repeated["data"]!["node"]!).ShouldBe((string)proposedLatest["result"]!["structuredContent"]!["data"]!["node"]!, "an identical call is the same operation");
        statelessExitCode.ShouldBe(0, statelessStderr);
        liveTokens.ShouldBe(0, "each bridge run revokes its own token");
        stderr.ShouldNotContain(environment["QUORIX_AGENT_KEY"]);
        stderr.ShouldNotContain("qxat.");
    }

    private static string Script => Path.Combine(AppContext.BaseDirectory, "Clients", "quorix-mcp-bridge.mjs");

    private static void RequireNode()
    {
        try
        {
            using Process probe = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            probe.WaitForExit(10_000);
            if (probe.ExitCode == 0)
            {
                return;
            }
        }
        catch (Win32Exception)
        {
            // Not installed; decided below.
        }

        if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("node is not on the PATH; the MCP bridge tests need Node.js 22 or later.");
        }

        Assert.Skip("node is not on the PATH; install Node.js 22 or later to run the MCP bridge tests.");
    }

    private static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static ProcessStartInfo StartInfo(IEnumerable<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        ProcessStartInfo info = new("node")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add(Script);
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (string name in new[] { "QUORIX_API", "QUORIX_AGENT_ID", "QUORIX_AGENT_KEY", "QUORIX_AGENT_KEY_FILE", "QUORIX_SCOPE", "QUORIX_BRIDGE_LOG", "HTTP_PROXY", "HTTPS_PROXY", "NODE_OPTIONS" })
        {
            info.Environment.Remove(name);
        }

        foreach ((string name, string value) in environment)
        {
            info.Environment[name] = value;
        }

        return info;
    }

    private static async Task<(int Code, string Stdout, string Stderr)> RunAsync(string[] arguments, IReadOnlyDictionary<string, string> environment)
    {
        using Process process = Process.Start(StartInfo(arguments, environment))!;
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(Ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(Ct);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(StepTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Disposing the handle would leave the Node child running: end it, as BridgeProcess.DisposeAsync does.
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }

        return (process.ExitCode, await stdout, await stderr);
    }

    /// <summary>The bridge in stdio mode: one JSON-RPC message per line each way.</summary>
    private sealed class BridgeProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _stderr = new();

        private BridgeProcess(Process process)
        {
            _process = process;
            _process.ErrorDataReceived += (_, e) =>
            {
                lock (_stderr)
                {
                    _stderr.AppendLine(e.Data);
                }
            };
            _process.BeginErrorReadLine();
        }

        public static BridgeProcess Start(IReadOnlyDictionary<string, string> environment) =>
            new(Process.Start(StartInfo([], environment))!);

        public async Task NotifyAsync(string method) => await WriteAsync(new { jsonrpc = "2.0", method });

        /// <summary>Sends a request and returns its answer, skipping notifications the server sends meanwhile.</summary>
        public async Task<JsonObject> RequestAsync(int id, string method, object parameters)
        {
            await WriteAsync(new { jsonrpc = "2.0", id, method, @params = parameters });
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(StepTimeout);
            while (true)
            {
                string? line = await _process.StandardOutput.ReadLineAsync(timeout.Token)
                    ?? throw new InvalidOperationException($"The bridge closed stdout before answering {method}: {Stderr}");
                JsonObject message = JsonNode.Parse(line)!.AsObject();
                if (message["id"] is JsonValue answered && answered.TryGetValue(out int answeredId) && answeredId == id && message["method"] is null)
                {
                    return message;
                }
            }
        }

        public async Task<(int ExitCode, string Stderr)> CloseAsync()
        {
            _process.StandardInput.Close();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(StepTimeout);
            await _process.WaitForExitAsync(timeout.Token);
            return (_process.ExitCode, Stderr);
        }

        public ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }

            _process.Dispose();
            return ValueTask.CompletedTask;
        }

        private string Stderr
        {
            get
            {
                lock (_stderr)
                {
                    return _stderr.ToString();
                }
            }
        }

        private async Task WriteAsync(object message)
        {
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), Ct);
            await _process.StandardInput.FlushAsync(Ct);
        }
    }
}

// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>
/// An HTTP handler that answers from recorded responses keyed by URL path, records each request, and never touches
/// the network. A path with no recorded response answers 404.
/// </summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _responses = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttp Serve(string path, string body) => Serve(path, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

    public FakeHttp ServeFixture(string path, string fixture) => Serve(path, Fixture(fixture));

    public FakeHttp Serve(string path, Func<HttpResponseMessage> response)
    {
        _responses[path] = response;
        return this;
    }

    public HttpClient Client() => new(this, disposeHandler: false);

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(_responses.TryGetValue(request.RequestUri!.AbsolutePath, out Func<HttpResponseMessage>? respond)
            ? respond()
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

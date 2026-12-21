// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Net.Http.Headers;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// What a person's browser does on the web site: sends the page's <c>Origin</c>, keeps the session cookie the
/// API sets, and answers passkey ceremonies with a <see cref="SoftAuthenticator"/>.
/// </summary>
public sealed class OwnerBrowser(ApiFactory factory, string peer = "203.0.113.10") : IDisposable
{
    public const string CookieName = "__Host-qx_owner";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HttpClient Client { get; } = factory.Client(peer);

    public SoftAuthenticator Authenticator { get; } = new();

    /// <summary>The <c>Origin</c> the browser sends; null sends none, as a non-browser client would.</summary>
    public string? Origin { get; set; } = ApiFactory.WebOrigin;

    /// <summary>The session cookie's value, once signed in.</summary>
    public string? Session { get; set; }

    /// <summary>The last <c>Set-Cookie</c> for the session cookie, as sent.</summary>
    public string? LastSetCookie { get; private set; }

    /// <summary>The owner ID of the last successful sign-in (<c>ow_…</c>).</summary>
    public string? OwnerId { get; private set; }

    public void Dispose()
    {
        Client.Dispose();
        Authenticator.Dispose();
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using HttpRequestMessage request = new(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (Origin is not null)
        {
            request.Headers.Add("Origin", Origin);
        }

        if (Session is not null)
        {
            request.Headers.Add("Cookie", $"{CookieName}={Session}");
        }

        HttpResponseMessage response = await Client.SendAsync(request, Ct);
        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies.Where(c => c.StartsWith(CookieName + "=", StringComparison.Ordinal)))
            {
                LastSetCookie = cookie;
                string value = SetCookieHeaderValue.Parse(cookie).Value.ToString();
                Session = value.Length == 0 ? null : value;
            }
        }

        return response;
    }

    public async Task<JsonObject> OptionsAsync(string path, object? body = null)
    {
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, path, body ?? new { });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await TestAgent.Json(response);
    }

    /// <summary>Runs a creation ceremony: options from <paramref name="optionsPath"/>, answered at <paramref name="completePath"/>.</summary>
    public async Task<HttpResponseMessage> CreateAsync(string optionsPath, object? optionsBody, string completePath)
    {
        JsonObject options = await OptionsAsync(optionsPath, optionsBody);
        return await SendAsync(HttpMethod.Post, completePath, new { ceremony = (string)options["ceremony"]!, credential = Authenticator.Create(options["public_key"]!) });
    }

    /// <summary>Creates an owner account with this browser's passkey and signs in.</summary>
    public async Task<HttpResponseMessage> RegisterAsync(string? displayName = null)
    {
        HttpResponseMessage response = await CreateAsync("/v1/owners/registration/options", new { display_name = displayName ?? NewName() }, "/v1/owners/registration");
        await RememberAsync(response);
        return response;
    }

    public async Task<HttpResponseMessage> SignInAsync()
    {
        JsonObject options = await OptionsAsync("/v1/owners/session/options");
        HttpResponseMessage response = await SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = (string)options["ceremony"]!, credential = Authenticator.Get(options["public_key"]!) });
        await RememberAsync(response);
        return response;
    }

    /// <summary>A browser whose owner account exists and is signed in.</summary>
    public static async Task<OwnerBrowser> SignedUpAsync(ApiFactory factory, string? displayName = null)
    {
        OwnerBrowser browser = new(factory);
        using HttpResponseMessage response = await browser.RegisterAsync(displayName);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return browser;
    }

    public static string NewName() => "Owner " + Guid.NewGuid().ToString("N")[..10];

    private async Task RememberAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            await response.Content.LoadIntoBufferAsync(Ct);
            OwnerId = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["owner_id"];
        }
    }
}

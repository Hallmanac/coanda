using System.Net;
using Coanda.Daemon.Api;
using Coanda.Daemon.Api.Middleware;
using Coanda.Daemon.Api.Portal;

namespace Coanda.Tests.Daemon.Portal;

/// <summary>The portal's files, served from the directory the daemon is given under /portal/ and nowhere else.</summary>
public sealed class PortalFilesTests
{
    private const string Secret = "outside-the-portal-7f3a";
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_directory_is_served_under_portal_with_the_security_headers_on_every_answer_and_nowhere_else()
    {
        using var temp = new TemporaryHome();
        string root = PortalDirectory(temp);
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = root }, None);

        foreach (string path in new[] { "/portal/", "/portal/index.html" })
        {
            using HttpResponseMessage page = await PortalCalls.SendAsync(daemon, HttpMethod.Get, path, null);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            Assert.Equal(await File.ReadAllTextAsync(Path.Combine(root, "index.html"), None), await page.Content.ReadAsStringAsync(None));
            AssertPortalHeaders(page);
        }

        using HttpResponseMessage style = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/css/site.css", null);
        Assert.Equal(HttpStatusCode.OK, style.StatusCode);
        Assert.Equal("text/css", style.Content.Headers.ContentType?.MediaType);
        AssertPortalHeaders(style);

        using HttpResponseMessage head = await PortalCalls.SendAsync(daemon, HttpMethod.Head, "/portal/index.html", null);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(None));
        AssertPortalHeaders(head);

        using HttpResponseMessage missing = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/nothing.html", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        AssertPortalHeaders(missing);

        // A file type the portal does not serve is not served, though the file is there.
        using HttpResponseMessage unknown = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/portal/notes.unknownkind", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // Sent raw, since a client would follow the redirect.
        (int bareStatus, string bare) = await PortalCalls.RawAsync(daemon, "GET", "/portal");
        Assert.Equal(302, bareStatus);
        Assert.Contains("\r\nLocation: /portal/\r\n", bare, StringComparison.Ordinal);
        Assert.Contains("\r\nContent-Security-Policy: default-src 'none';", bare, StringComparison.Ordinal);

        // The route matches without regard to case: the bare folder still redirects, and a file is still served.
        (int upperStatus, _) = await PortalCalls.RawAsync(daemon, "GET", "/PORTAL");
        Assert.Equal(302, upperStatus);
        using HttpResponseMessage upper = await PortalCalls.SendAsync(daemon, HttpMethod.Get, "/Portal/index.html", null);
        Assert.Equal(HttpStatusCode.OK, upper.StatusCode);
        AssertPortalHeaders(upper);

        // No fallback outside the prefix, even for a call holding the daemon token.
        foreach (string path in new[] { "/", "/index.html", "/css/site.css" })
        {
            using HttpResponseMessage outside = await PortalCalls.SendAsync(daemon, HttpMethod.Get, path, daemon.Info.Token);
            Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
            Assert.DoesNotContain("portal fixture", await outside.Content.ReadAsStringAsync(None), StringComparison.Ordinal);
        }

        // A write is not a file request.
        using HttpResponseMessage posted = await PortalCalls.SendAsync(daemon, HttpMethod.Post, "/portal/index.html", null, new { });
        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);

        await daemon.StopAsync(None);
    }

    [Theory]
    [InlineData("/portal/../secret.txt")]
    [InlineData("/portal/css/../../secret.txt")]
    [InlineData("/portal/%2e%2e/secret.txt")]
    [InlineData("/portal/%2E%2E/secret.txt")]
    [InlineData("/portal/..%2fsecret.txt")]
    [InlineData("/portal/..%2Fsecret.txt")]
    [InlineData("/portal/%2e%2e%2fsecret.txt")]
    [InlineData("/portal/..\\secret.txt")]
    [InlineData("/portal/..%5csecret.txt")]
    [InlineData("/portal/%5c..%5csecret.txt")]
    [InlineData("/portal/css\\..\\..\\secret.txt")]
    [InlineData("/portal/.%2e/secret.txt")]
    public async Task A_path_that_tries_to_leave_the_directory_answers_a_client_error_and_no_byte_of_the_file_outside_it(string target)
    {
        using var temp = new TemporaryHome();
        await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = PortalDirectory(temp) }, None);

        // Holding the daemon token, so the token check is not what keeps the file in.
        foreach (string method in new[] { "GET", "HEAD" })
        {
            (int status, string answer) = await PortalCalls.RawAsync(daemon, method, target, daemon.Info.Token);
            Assert.InRange(status, 400, 499);
            Assert.DoesNotContain(Secret, answer, StringComparison.Ordinal);
        }

        await daemon.StopAsync(None);
    }

    [Fact]
    public async Task With_no_directory_every_path_under_portal_answers_that_the_portal_is_not_installed()
    {
        using var temp = new TemporaryHome();
        foreach (string? root in new[] { null, Path.Combine(temp.Home.Path, "no-such-portal") })
        {
            await using RunningDaemon daemon = await Daemons.StartAsync(temp.Home, new DaemonOptions { PortalPath = root }, None);
            foreach (string path in new[] { "/portal/", "/portal/index.html" })
            {
                using HttpResponseMessage answer = await PortalCalls.SendAsync(daemon, HttpMethod.Get, path, null);
                Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
                Assert.Equal(PortalFiles.NotInstalled, await answer.Content.ReadAsStringAsync(None));
                AssertPortalHeaders(answer);
            }

            await daemon.StopAsync(None);
        }
    }

    /// <summary>
    /// A portal directory under the home holding a page, a stylesheet in a folder, and a file of a kind the portal does not
    /// serve, with a file beside the directory, outside it, that no request may read.
    /// </summary>
    private static string PortalDirectory(TemporaryHome temp)
    {
        string root = Path.Combine(temp.Home.Path, "portal");
        Directory.CreateDirectory(Path.Combine(root, "css"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Daemon", "Portal", "Fixture", "index.html"), Path.Combine(root, "index.html"));
        File.WriteAllText(Path.Combine(root, "css", "site.css"), "body { color: black; }");
        File.WriteAllText(Path.Combine(root, "notes.unknownkind"), "not served");
        File.WriteAllText(Path.Combine(temp.Home.Path, "secret.txt"), Secret);
        File.WriteAllText(Path.Combine(temp.Home.Path, "index.html"), Secret);
        return root;
    }

    internal static void AssertPortalHeaders(HttpResponseMessage response)
    {
        foreach ((string name, string value) in TokenMiddleware.PortalHeaders)
        {
            Assert.True(response.Headers.TryGetValues(name, out IEnumerable<string>? values), $"The answer carries no {name} header.");
            Assert.Equal(value, Assert.Single(values));
        }

        Assert.Equal(
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
            Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Resource-Policy")));
    }
}

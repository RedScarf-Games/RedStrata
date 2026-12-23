using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Transports;
using RedStrata.Testing;

namespace RedStrata.Mcp.Tests;

public sealed class HttpTransportTests
{
    private const string Initialize =
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}";
    private const string ToolsList = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}";

    private static async Task<(HttpTransport transport, HttpClient client, Uri endpoint)> StartAsync(string? token = null)
    {
        var server = McpTestHost.CreateServer(o =>
        {
            o.Http.Port = 0;
            o.Http.BearerToken = token;
        });
        McpTestHost.RegisterEcho(server);
        var transport = new HttpTransport(server, new Logger(new RingLogSink(64), "mcp.test"));
        await transport.StartAsync(CancellationToken.None);
        var endpoint = new Uri("http://127.0.0.1:" + transport.Port + "/mcp");
        return (transport, new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, endpoint);
    }

    private static HttpRequestMessage Post(Uri endpoint, string body, string? session = null, string? origin = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-06-18");
        if (session is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
        if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
        if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
        return request;
    }

    [Test]
    public async Task SessionHeaderFlowIssuesIdAndRequiresIt()
    {
        var (transport, client, endpoint) = await StartAsync();
        try
        {
            using var init = await client.SendAsync(Post(endpoint, Initialize));
            Assert.Equal(HttpStatusCode.OK, init.StatusCode);
            Assert.Equal("application/json", init.Content.Headers.ContentType?.MediaType);
            Assert.True(init.Headers.TryGetValues("Mcp-Session-Id", out var ids), "Session id must be issued.");
            string session = System.Linq.Enumerable.First(ids!);
            Assert.True(session.Length > 0, "Session id must not be empty.");

            using var missing = await client.SendAsync(Post(endpoint, ToolsList));
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

            using var unknown = await client.SendAsync(Post(endpoint, ToolsList, session: "not-a-session"));
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

            using var ok = await client.SendAsync(Post(endpoint, ToolsList, session: session));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            string body = await ok.Content.ReadAsStringAsync();
            Assert.True(body.Contains("\"echo\""), "tools/list should include the echo tool.");

            using var del = new HttpRequestMessage(HttpMethod.Delete, endpoint);
            del.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            using var deleted = await client.SendAsync(del);
            Assert.True((int)deleted.StatusCode < 300, "DELETE should end the session.");

            using var after = await client.SendAsync(Post(endpoint, ToolsList, session: session));
            Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        }
        finally
        {
            client.Dispose();
            await transport.StopAsync();
        }
    }

    [Test]
    public async Task GetReturnsMethodNotAllowed()
    {
        var (transport, client, endpoint) = await StartAsync();
        try
        {
            using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, endpoint));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
        finally
        {
            client.Dispose();
            await transport.StopAsync();
        }
    }

    [Test]
    public async Task ForeignOriginIsRejected()
    {
        var (transport, client, endpoint) = await StartAsync();
        try
        {
            using var response = await client.SendAsync(Post(endpoint, Initialize, origin: "https://evil.example"));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            client.Dispose();
            await transport.StopAsync();
        }
    }

    [Test]
    public async Task LoopbackOriginIsAccepted()
    {
        var (transport, client, endpoint) = await StartAsync();
        try
        {
            using var response = await client.SendAsync(Post(endpoint, Initialize, origin: "http://localhost"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            client.Dispose();
            await transport.StopAsync();
        }
    }

    [Test]
    public async Task MissingBearerTokenIsRejected()
    {
        var (transport, client, endpoint) = await StartAsync(token: "s3cret-token");
        try
        {
            using var none = await client.SendAsync(Post(endpoint, Initialize));
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);

            using var wrong = await client.SendAsync(Post(endpoint, Initialize, bearer: "wrong"));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

            using var right = await client.SendAsync(Post(endpoint, Initialize, bearer: "s3cret-token"));
            Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        }
        finally
        {
            client.Dispose();
            await transport.StopAsync();
        }
    }
}

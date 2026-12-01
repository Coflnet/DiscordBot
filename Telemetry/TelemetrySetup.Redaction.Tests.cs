using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using NUnit.Framework;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Coflnet.DiscordBot.Telemetry;

/// <summary>
/// End to end: real AddCoflnetCore + AddBotTracing pipeline, real OTLP exporter, local receiver.
/// Requests carry a Discord URL but are routed to a local server, nothing here reaches the internet.
/// </summary>
public class TelemetryTokenRedactionTests
{
    private const string Secret = "SECRETtokenXYZ.abc_123%2Bdef";
    private const string SecretPart = "SECRETtokenXYZ";
    private const string Id = "123456789012345678";

    private sealed class Receiver : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly List<byte[]> bodies;
        public string Url { get; }

        private Receiver(WebApplication app, List<byte[]> bodies) { this.app = app; this.bodies = bodies; Url = app.Urls.First(); }

        public static async Task<Receiver> Start(bool grpc)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.WebHost.ConfigureKestrel(k => k.ConfigureEndpointDefaults(
                l => l.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));
            var app = builder.Build();
            var bodies = new List<byte[]>();
            app.MapFallback(async ctx =>
            {
                using var ms = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(ms);
                lock (bodies) bodies.Add(ms.ToArray());
                if (!grpc) return;
                ctx.Response.ContentType = "application/grpc";
                await ctx.Response.Body.WriteAsync(new byte[5]);
                ctx.Response.AppendTrailer("grpc-status", "0");
            });
            await app.StartAsync();
            return new Receiver(app, bodies);
        }

        public string Exported()
        {
            lock (bodies) return string.Concat(bodies.Select(b => Encoding.Latin1.GetString(b)));
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class FakeDiscord : IAsyncDisposable
    {
        private readonly WebApplication app;
        public int Port { get; }

        private FakeDiscord(WebApplication app) { this.app = app; Port = new Uri(app.Urls.First()).Port; }

        public static async Task<FakeDiscord> Start()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            // app.Run answers every path, MapFallback skips paths whose last segment looks like a file name.
            app.Run(ctx =>
            {
                var redirect = ctx.Request.Host.Host == "discord.com" && ctx.Request.Headers.ContainsKey("X-Redirect");
                ctx.Response.StatusCode = redirect ? 302 : int.Parse(ctx.Request.Headers["X-Status"].FirstOrDefault() ?? "200");
                if (redirect)
                    ctx.Response.Headers.Location = "http://discordapp.com" + ctx.Request.Path.ToUriComponent() + ctx.Request.QueryString;
                return Task.CompletedTask;
            });
            await app.StartAsync();
            return new FakeDiscord(app);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    /// <summary>Resolves every host to the local fake; ptb.discord.com refuses the connection.</summary>
    private static HttpClient LocalOnlyClient(int port) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (context, token) =>
        {
            if (context.DnsEndPoint.Host.StartsWith("ptb.", StringComparison.Ordinal))
                throw new SocketException((int)SocketError.ConnectionRefused);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, port, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
    });

    private static Dictionary<string, string?> Settings(string receiverUrl, bool grpc) => grpc
        ? new() { ["OTEL_SERVICE_NAME"] = "discord-bot", ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = receiverUrl }
        : new() { ["OTEL_SERVICE_NAME"] = "discord-bot", ["OTEL_EXPORTER_OTLP_ENDPOINT"] = receiverUrl };

    private static async Task<string> Send(HttpClient http, string url, string status, bool redirect)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Status", status);
        if (redirect)
            request.Headers.Add("X-Redirect", "1");
        try
        {
            using var response = await http.SendAsync(request);
            return ((int)response.StatusCode).ToString();
        }
        catch (HttpRequestException) { return "failed"; }
    }

    private static async Task WaitFor(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "timed out waiting for " + what);
            await Task.Delay(25);
        }
    }

    private static List<Activity> Snapshot(TelemetrySetupTests.Collector collector)
    {
        lock (collector.Ended) return collector.Ended.ToList();
    }

    private static bool IsFakeDiscordServerSpan(Activity a)
        => a.Kind == ActivityKind.Server && (a.GetTagItem("url.path") as string)?.StartsWith("/api/v10/") == true;

    /// <summary>Runs one request scenario and returns everything the OTLP exporter sent.</summary>
    private static async Task<string> Export(bool grpc, bool underInteraction, string host, string status, string path, bool redirect = false)
    {
        await using var receiver = await Receiver.Start(grpc);
        await using var discord = await FakeDiscord.Start();
        var collector = new TelemetrySetupTests.Collector();
        await using var app = TelemetrySetupTests.BuildLikeProgram(Settings(receiver.Url, grpc), collector);
        await app.StartAsync();
        try
        {
            using var http = LocalOnlyClient(discord.Port);
            using var interaction = underInteraction ? BotTelemetry.Source.StartActivity("discord.slash test", ActivityKind.Server) : null;
            Assert.That(underInteraction && interaction == null, Is.False, "interaction source is not listened to");
            var result = await Send(http, $"http://{host}{path}", status, redirect);
            interaction?.Stop();
            var connectionFails = host.StartsWith("ptb.", StringComparison.Ordinal);
            Assert.That(result, Is.EqualTo(connectionFails ? "failed" : redirect ? "200" : status), "the fake did not answer as intended");
            var expectedServerSpans = connectionFails ? 0 : redirect ? 2 : 1;
            await WaitFor(() => Snapshot(collector).Any(a => a.Kind == ActivityKind.Client)
                && Snapshot(collector).Count(IsFakeDiscordServerSpan) >= expectedServerSpans, "client and server span to end");
            Assert.That(app.Services.GetRequiredService<TracerProvider>().ForceFlush(10000), Is.True);
            await WaitFor(() => receiver.Exported().Contains(Id), "the exported spans to arrive");
            return receiver.Exported();
        }
        finally { await app.StopAsync(); }
    }

    private static void AssertRedacted(string exported, string route = "webhooks")
    {
        Assert.That(exported, Does.Not.Contain(SecretPart), "token reached the OTLP exporter");
        Assert.That(exported, Does.Contain("discord.com"));
        Assert.That(exported, Does.Contain(route + "/" + Id + "/[redacted]"));
    }

    private static string Webhook(string suffix = "") => $"/api/v10/webhooks/{Id}/{Secret}{suffix}";

    [TestCase(false)]
    [TestCase(true)]
    public async Task TokenIsNotExportedForChildOfInteractionSpan(bool grpc)
        => AssertRedacted(await Export(grpc, true, "discord.com", "200", Webhook("/messages/@original")));

    [TestCase(false)]
    [TestCase(true)]
    public async Task TokenIsNotExportedForRootSpanWithoutInteraction(bool grpc)
        => AssertRedacted(await Export(grpc, false, "discord.com", "200", Webhook()));

    [TestCase(false)]
    [TestCase(true)]
    public async Task TokenIsNotExportedWhenDiscordAnswersWithAnError(bool grpc)
        => AssertRedacted(await Export(grpc, true, "discord.com", "500", $"/api/v10/interactions/{Id}/{Secret}/callback"), "interactions");

    [TestCase(false)]
    [TestCase(true)]
    public async Task TokenIsNotExportedWhenTheConnectionFails(bool grpc)
        => AssertRedacted(await Export(grpc, true, "ptb.discord.com", "200", Webhook()));

    [Test]
    public async Task TokenIsNotExportedOnEitherHopOfARedirect()
    {
        var exported = await Export(false, true, "discord.com", "200", Webhook(), redirect: true);
        AssertRedacted(exported);
        Assert.That(exported, Does.Contain("discordapp.com"), "second hop was not exported");
    }

    [Test]
    public async Task RedactionRunsBeforeTheExportProcessorInThePipeline()
    {
        await using var receiver = await Receiver.Start(false);
        await using var app = TelemetrySetupTests.BuildLikeProgram(Settings(receiver.Url, false));
        await app.StartAsync();
        try
        {
            var provider = app.Services.GetRequiredService<TracerProvider>();
            var root = provider.GetType().GetProperty("Processor", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)?.GetValue(provider)
                ?? throw new InvalidOperationException("TracerProvider has no Processor property, SDK internals changed: " + provider.GetType().Name);
            var toList = root.GetType().GetMethod("ToReadOnlyList", BindingFlags.NonPublic | BindingFlags.Instance);
            var list = toList == null ? new[] { root } : ((System.Collections.IEnumerable)toList.Invoke(root, null)!).Cast<object>();
            var names = list.Select(p => p.GetType().Name).ToList();
            var redaction = names.FindIndex(n => n == "DiscordTokenRedactionProcessor");
            var export = names.FindIndex(n => n.Contains("Export"));
            Assert.That(redaction, Is.GreaterThanOrEqualTo(0), string.Join(", ", names));
            Assert.That(export, Is.GreaterThanOrEqualTo(0), string.Join(", ", names));
            Assert.That(redaction, Is.LessThan(export), string.Join(", ", names));
        }
        finally { await app.StopAsync(); }
    }
}

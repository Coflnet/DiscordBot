using System.Net;
using NUnit.Framework;
using Octokit;
using Octokit.Internal;

public class FileIssueTests
{
    private sealed class RecordingHttpClient : IHttpClient
    {
        public List<(HttpMethod Method, string Path, string Authorization)> Requests { get; } = new();

        public Task<IResponse> Send(IRequest request, CancellationToken cancellationToken, Func<object, object>? preprocessResponseBody = null)
        {
            request.Headers.TryGetValue("Authorization", out var authorization);
            Requests.Add((request.Method, request.Endpoint.ToString(), authorization ?? ""));
            return Task.FromResult<IResponse>(new JsonResponse("{\"number\":7,\"node_id\":\"I_7\",\"body\":\"\"}"));
        }

        public void SetRequestTimeout(TimeSpan timeout) { }

        public void Dispose() { }
    }

    private sealed record JsonResponse(object Body) : IResponse
    {
        public IReadOnlyDictionary<string, string> Headers { get; } = new Dictionary<string, string>();
        public ApiInfo ApiInfo { get; } = new(new Dictionary<string, Uri>(), new List<string>(), new List<string>(), "", new RateLimit());
        public HttpStatusCode StatusCode => HttpStatusCode.OK;
        public string ContentType => "application/json";
    }

    private static GitHubClient Client(string token, IHttpClient http)
        => new(new Connection(new ProductHeaderValue("test"), GitHubClient.GitHubApiUrl,
            new InMemoryCredentialStore(new Credentials(token)), http, new SimpleJsonSerializer()));

    [Test]
    public async Task IssueIsWrittenWithTheAuthorTokenAndAssignedWithTheBotToken()
    {
        var http = new RecordingHttpClient();
        var issue = await GithubCommands.FileIssue(Client("author-token", http), Client("bot-token", http),
            "SkyModCommands", new NewIssue("title") { Body = "body" }, number => $"<!-- marker {number} -->");

        Assert.Multiple(() =>
        {
            Assert.That(issue.Number, Is.EqualTo(7));
            var issueWrites = http.Requests.Where(r => !r.Path.Contains("assignees")).ToList();
            Assert.That(issueWrites, Has.Count.EqualTo(2), "create and evidence marker update");
            Assert.That(issueWrites.Select(r => r.Authorization), Has.All.Contains("author-token"));
            var assign = http.Requests.Single(r => r.Path.Contains("assignees"));
            Assert.That(assign.Authorization, Does.Contain("bot-token"));
        });
    }

    [Test]
    public async Task NoMarkerMeansNoBodyUpdate()
    {
        var http = new RecordingHttpClient();
        await GithubCommands.FileIssue(Client("author-token", http), Client("bot-token", http),
            "OtherRepo", new NewIssue("title") { Body = "body" }, _ => null);

        Assert.That(http.Requests.Select(r => r.Path), Has.Exactly(1).Not.Contains("assignees"));
    }
}

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Octokit;
using Octokit.Internal;

public class FileIssueTests
{
    private sealed class RecordingHttpClient(Func<IRequest, bool>? fails = null) : IHttpClient
    {
        public List<(HttpMethod Method, string Path, string Authorization, string Body)> Requests { get; } = new();

        public Task<IResponse> Send(IRequest request, CancellationToken cancellationToken, Func<object, object>? preprocessResponseBody = null)
        {
            request.Headers.TryGetValue("Authorization", out var authorization);
            Requests.Add((request.Method, request.Endpoint.ToString(), authorization ?? "", request.Body?.ToString() ?? ""));
            if (fails?.Invoke(request) == true)
                throw new ApiException("private failure detail", HttpStatusCode.NotFound);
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
        var (issue, warnings) = await GithubCommands.FileIssue(Client("author-token", http), Client("bot-token", http),
            "SkyModCommands", new NewIssue("title") { Body = "body" }, number => $"<!-- marker {number} -->",
            GitHubClientProvider.LegacyOperatorId, _ => Task.CompletedTask, NullLogger<GithubCommands>.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(issue.Number, Is.EqualTo(7));
            Assert.That(warnings, Is.Empty);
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
            "OtherRepo", new NewIssue("title") { Body = "body" }, _ => null,
            GitHubClientProvider.LegacyOperatorId, _ => Task.CompletedTask, NullLogger<GithubCommands>.Instance);

        Assert.That(http.Requests.Select(r => r.Path), Has.Exactly(1).Not.Contains("assignees"));
    }

    [TestCase("skysniper", GitHubClientProvider.LegacyOperatorId, true)]
    [TestCase("SkySniper", 42UL, false)]
    [TestCase("OtherRepo", GitHubClientProvider.LegacyOperatorId, false)]
    public async Task OnlyTheOperatorAutomaticallyAssignsTheDevServerAgent(string repository, ulong invokingUserId, bool assignsAgent)
    {
        var http = new RecordingHttpClient();
        await GithubCommands.FileIssue(Client("author-token", http), Client("bot-token", http),
            repository, new NewIssue("title") { Body = "body" }, _ => null,
            invokingUserId, _ => Task.CompletedTask, NullLogger<GithubCommands>.Instance);

        var assignment = http.Requests.Single(r => r.Path.EndsWith("/assignees"));
        Assert.That(assignment.Body, Does.Contain("\"Ekwav\""));
        Assert.That(assignment.Body.Contains("\"ekwav-agent\""), Is.EqualTo(assignsAgent));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task FollowupFailuresPreserveTheIssueAndReportEachFailure(bool assignmentFails, bool boardFails)
    {
        var http = new RecordingHttpClient(request => assignmentFails && request.Endpoint.ToString().EndsWith("/assignees"));
        string? boardIssueId = null;
        var (issue, warnings) = await GithubCommands.FileIssue(Client("author-token", http), Client("bot-token", http),
            "SkyModCommands", new NewIssue("title") { Body = "body" }, _ => null, 42,
            issueId =>
            {
                boardIssueId = issueId;
                return boardFails ? Task.FromException(new InvalidOperationException("private board detail")) : Task.CompletedTask;
            }, NullLogger<GithubCommands>.Instance);

        var expectedWarnings = new List<string>();
        if (assignmentFails)
            expectedWarnings.Add("Could not assign the issue.");
        if (boardFails)
            expectedWarnings.Add("Could not add the issue to the project board.");
        Assert.Multiple(() =>
        {
            Assert.That(issue.Number, Is.EqualTo(7));
            Assert.That(http.Requests.Count(r => r.Path.EndsWith("/assignees")), Is.EqualTo(1));
            Assert.That(boardIssueId, Is.EqualTo(issue.NodeId));
            Assert.That(warnings, Is.EqualTo(expectedWarnings));
        });
    }

    [Test]
    public void RequiredEvidenceFailureSkipsAssignmentAndTheBoard()
    {
        var http = new RecordingHttpClient(request => request.Body?.ToString()?.Contains("marker") == true);
        var boardAttempted = false;
        Assert.ThrowsAsync<GithubCommands.IssueMarkerFinalizationException>(() => GithubCommands.FileIssue(
            Client("author-token", http), Client("bot-token", http), "SkyModCommands", new NewIssue("title") { Body = "body" },
            _ => "<!-- marker -->", GitHubClientProvider.LegacyOperatorId,
            _ => { boardAttempted = true; return Task.CompletedTask; }, NullLogger<GithubCommands>.Instance));

        Assert.That(http.Requests.Select(r => r.Path), Has.None.EndsWith("/assignees"));
        Assert.That(boardAttempted, Is.False);
    }
}

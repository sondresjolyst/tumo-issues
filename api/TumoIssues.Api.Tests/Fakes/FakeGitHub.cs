using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TumoIssues.Api.GitHub;

namespace TumoIssues.Api.Tests.Fakes;

/// <summary>A request the fake received.</summary>
public sealed record RecordedRequest(HttpMethod Method, string Path, string Query, string? Authorization, string Body);

/// <summary>An installation of the GitHub App on an account.</summary>
public sealed record FakeInstallation(long Id, long AccountId);

/// <summary>The GitHub user the fake signs in.</summary>
public sealed record FakeGitHubUser(long Id, string Login, string? Name, string Email);

/// <summary>
/// Stands in for github.com and api.github.com. Routes match on method and path, where a <c>{name}</c> segment
/// matches any one segment. Every request is recorded. A request without a route gets 404.
/// </summary>
public sealed partial class FakeGitHub : HttpMessageHandler
{
    public static readonly FakeGitHubUser Owner = new(1001, "owner", "Owen Owner", "owner@example.com");
    public static readonly FakeGitHubUser Stranger = new(2002, "stranger", null, "stranger@example.com");

    private readonly List<Route> _defaultRoutes = [];
    private readonly List<Route> _routes = [];

    public FakeGitHub()
    {
        MapDefault(HttpMethod.Post, "/login/oauth/access_token", _ => Json(new
        {
            access_token = AccessToken,
            token_type = "bearer",
            expires_in = 28800,
            refresh_token = RefreshToken,
            refresh_token_expires_in = 15897600,
        }));
        MapDefault(HttpMethod.Get, "/user", _ => Json(new { id = User.Id, login = User.Login, name = User.Name }));
        MapDefault(HttpMethod.Get, "/user/emails", _ => Json(new[] { new { email = User.Email, primary = true, verified = true } }));

        MapDefault(HttpMethod.Get, "/app/installations", _ => Json(Installations.Select(i => new { id = i.Id, account = new { id = i.AccountId } })));
        MapDefault(HttpMethod.Post, "/app/installations/{id}/access_tokens", r =>
        {
            var installationId = long.Parse(r.Path.Split('/')[3], System.Globalization.CultureInfo.InvariantCulture);
            if (!Installations.Any(i => i.Id == installationId))
                return Json(new { message = "Not Found" }, HttpStatusCode.NotFound);
            var issued = Interlocked.Increment(ref _tokensIssued);
            return Json(new { token = $"ghs_fake_{issued}", expires_at = InstallationTokenExpiresAt }, HttpStatusCode.Created);
        });
        MapDefault(HttpMethod.Get, "/repos/{owner}/{repo}", r =>
            Repos.FirstOrDefault(repo => string.Equals("/repos/" + repo.FullName, r.Path, StringComparison.OrdinalIgnoreCase)) is { } found
                ? Json(found)
                : Json(new { message = "Not Found" }, HttpStatusCode.NotFound));
        MapDefault(HttpMethod.Get, "/installation/repositories", r => Page(r, Repos, items => new { total_count = items.Count, repositories = items }));
        MapDefault(HttpMethod.Get, "/repos/{owner}/{repo}/issues", r => Served(r, Page(r, SinceFilter(ForRepo(Issues, r), r, i => i.UpdatedAt), items => items)));
        // Before the comment listing, which is added later and so wins over this route for "comments".
        MapDefault(HttpMethod.Get, "/repos/{owner}/{repo}/issues/{number}", r =>
        {
            var number = int.Parse(r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)[4], System.Globalization.CultureInfo.InvariantCulture);
            var issues = ForRepo(Issues, r);
            lock (issues)
                return issues.FirstOrDefault(i => i.Number == number) is { } issue ? Json(issue) : Json(new { message = "Not Found" }, HttpStatusCode.NotFound);
        });
        MapDefault(HttpMethod.Get, "/repos/{owner}/{repo}/issues/comments", r => Served(r, Page(r, SinceFilter(ForRepo(Comments, r), r, c => c.UpdatedAt), items => items)));
        MapDefault(HttpMethod.Get, "/repos/{owner}/{repo}/labels", r => Page(r, ForRepo(Labels, r), items => items));
        MapDefault(HttpMethod.Post, "/repos/{owner}/{repo}/issues/{number}/labels", r => ChangeLabels(r, (labels, name) =>
            labels.Any(l => l.Name == name) ? labels : [.. labels, new GhLabel(name, "ededed")]));
        MapDefault(HttpMethod.Delete, "/repos/{owner}/{repo}/issues/{number}/labels/{name}", r => ChangeLabels(r, (labels, name) =>
            labels.Any(l => l.Name == name) ? [.. labels.Where(l => l.Name != name)] : null));
    }

    /// <summary>
    /// Adds or removes a label on an issue in <see cref="Issues"/> and answers with its labels, like GitHub. The name
    /// comes from the POST body or the last path segment. A missing issue, or a change that returns null, gets 404.
    /// </summary>
    private HttpResponseMessage ChangeLabels(RecordedRequest request, Func<IReadOnlyList<GhLabel>, string, IReadOnlyList<GhLabel>?> change)
    {
        var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var number = int.Parse(segments[4], System.Globalization.CultureInfo.InvariantCulture);
        var name = request.Method == HttpMethod.Delete
            ? Uri.UnescapeDataString(segments[6])
            : JsonElement.Parse(request.Body).GetProperty("labels")[0].GetString()!;
        var issues = ForRepo(Issues, request);
        lock (issues)
        {
            var index = issues.FindIndex(i => i.Number == number);
            var labels = index < 0 ? null : change(issues[index].Labels, name);
            if (labels is null)
                return Json(new { message = "Not Found" }, HttpStatusCode.NotFound);
            issues[index] = issues[index] with { Labels = labels };
            return Json(labels);
        }
    }

    /// <summary>The installations <c>/app/installations</c> lists.</summary>
    public List<FakeInstallation> Installations { get; } = [new(77, Owner.Id)];

    /// <summary>When the next installation tokens expire.</summary>
    public DateTimeOffset InstallationTokenExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(1);

    public List<GhRepository> Repos { get; } = [];

    /// <summary>Issues by repository full name.</summary>
    public Dictionary<string, List<GhIssue>> Issues { get; } = [];

    public Dictionary<string, List<GhComment>> Comments { get; } = [];

    public Dictionary<string, List<GhLabel>> Labels { get; } = [];

    /// <summary>Runs after an issue or comment list page is built, to change data between two pages.</summary>
    public Action<RecordedRequest>? AfterListPage { get; set; }

    private int _tokensIssued;

    private HttpResponseMessage Served(RecordedRequest request, HttpResponseMessage response)
    {
        AfterListPage?.Invoke(request);
        return response;
    }

    /// <summary>The items updated at or after <c>since</c>, oldest update first, like GitHub with sort=updated and direction=asc.</summary>
    private static List<T> SinceFilter<T>(List<T> all, RecordedRequest request, Func<T, DateTimeOffset> updated)
    {
        var since = System.Web.HttpUtility.ParseQueryString(request.Query)["since"];
        var from = since is null ? DateTimeOffset.MinValue : DateTimeOffset.Parse(since, System.Globalization.CultureInfo.InvariantCulture);
        lock (all)
            return [.. all.Where(i => updated(i) >= from).OrderBy(updated)];
    }

    private static List<T> ForRepo<T>(Dictionary<string, List<T>> byRepo, RecordedRequest request)
    {
        var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return byRepo.GetValueOrDefault($"{segments[1]}/{segments[2]}") ?? [];
    }

    /// <summary>Answers one page of the list, with a <c>Link</c> header to the next page like GitHub sends.</summary>
    private static HttpResponseMessage Page<T>(RecordedRequest request, List<T> all, Func<List<T>, object> shape)
    {
        var query = System.Web.HttpUtility.ParseQueryString(request.Query);
        var perPage = int.TryParse(query["per_page"], out var size) ? size : 30;
        var page = int.TryParse(query["page"], out var number) ? number : 1;
        List<T> items;
        lock (all)
            items = [.. all.Skip((page - 1) * perPage).Take(perPage)];
        var response = Json(shape(items));
        if (page * perPage < all.Count)
        {
            query["page"] = (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            response.Headers.Add("Link", $"<https://api.github.test{request.Path}?{query}>; rel=\"next\"");
        }
        return response;
    }

    /// <summary>The GitHub user behind the next code exchange.</summary>
    public FakeGitHubUser User { get; set; } = Owner;

    public string AccessToken { get; set; } = "gho_fake_access";

    public string RefreshToken { get; set; } = "ghr_fake_refresh";

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    /// <summary>Puts the defaults back and forgets the added routes and the recorded requests. Test classes call it per test.</summary>
    public void Reset()
    {
        lock (_routes)
            _routes.Clear();
        User = Owner;
        Installations.Clear();
        Installations.Add(new FakeInstallation(77, Owner.Id));
        InstallationTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
        _tokensIssued = 0;
        Repos.Clear();
        Issues.Clear();
        Comments.Clear();
        Labels.Clear();
        AfterListPage = null;
        AccessToken = "gho_fake_access";
        RefreshToken = "ghr_fake_refresh";
        Requests.Clear();
    }

    /// <summary>Adds a route for the current test, which <see cref="Reset"/> removes. It wins over the defaults and over earlier added routes.</summary>
    public void Map(HttpMethod method, string pathTemplate, Func<RecordedRequest, HttpResponseMessage> respond)
    {
        lock (_routes)
            _routes.Insert(0, new Route(method, PathPattern(pathTemplate), respond));
    }

    /// <summary>Adds a route that every test has. Later tasks add their GitHub routes here, in the constructor.</summary>
    private void MapDefault(HttpMethod method, string pathTemplate, Func<RecordedRequest, HttpResponseMessage> respond) =>
        _defaultRoutes.Insert(0, new Route(method, PathPattern(pathTemplate), respond));

    private static Regex PathPattern(string template) =>
        new("^" + SegmentParameter().Replace(Regex.Escape(template), "[^/]+") + "$", RegexOptions.IgnoreCase);

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, uri.AbsolutePath, uri.Query, request.Headers.Authorization?.ToString(), body);
        Requests.Enqueue(recorded);
        Route[] added;
        lock (_routes)
            added = [.. _routes];
        var route = added.Concat(_defaultRoutes)
            .FirstOrDefault(r => r.Method == request.Method && r.Path.IsMatch(uri.AbsolutePath));
        return route is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : route.Respond(recorded);
    }

    private sealed record Route(HttpMethod Method, Regex Path, Func<RecordedRequest, HttpResponseMessage> Respond);

    [GeneratedRegex(@"\\\{[^/]+?}")]
    private static partial Regex SegmentParameter();
}

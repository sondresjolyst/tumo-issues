using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

/// <summary>
/// The owner's filters for a page of issues. <see cref="RepoIds"/> and <see cref="Labels"/> are comma-separated.
/// <see cref="Q"/> searches the title, or the number when it is <c>#123</c> or digits.
/// </summary>
public sealed record IssueFilterQuery(string? RepoIds, string? Labels, string? Q, bool? HideBots);

public sealed class IssueFilterQueryValidator : AbstractValidator<IssueFilterQuery>
{
    public IssueFilterQueryValidator()
    {
        RuleFor(q => q.RepoIds).ValidRepoIds();
        RuleFor(q => q.Labels).ValidLabels();
        RuleFor(q => q.Q).ValidSearch();
    }
}

/// <summary>The rules for the filter fields, shared by every query that carries them.</summary>
public static class IssueFilterRules
{
    public static IRuleBuilderOptions<T, string?> ValidRepoIds<T>(this IRuleBuilder<T, string?> rule) => rule
        .Must(ids => IssueFilters.Split(ids).All(id => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        .WithMessage("Repository IDs must be numbers.")
        .Must(ids => IssueFilters.Split(ids).Length <= IssueFilters.MaxRepoIds)
        .WithMessage($"At most {IssueFilters.MaxRepoIds} repositories.");

    public static IRuleBuilderOptions<T, string?> ValidLabels<T>(this IRuleBuilder<T, string?> rule) => rule
        .Must(labels => IssueFilters.Split(labels).Length <= IssueFilters.MaxLabels)
        .WithMessage($"At most {IssueFilters.MaxLabels} labels.");

    public static IRuleBuilderOptions<T, string?> ValidSearch<T>(this IRuleBuilder<T, string?> rule) => rule
        .MaximumLength(IssueFilters.MaxSearchLength);
}

/// <summary>Applies <see cref="IssueFilterQuery"/> to issues, the same way on every page.</summary>
public static class IssueFilters
{
    public const int MaxRepoIds = 50;
    public const int MaxLabels = 50;
    public const int MaxSearchLength = 200;

    public static string[] Split(string? list) =>
        list?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    public static IQueryable<Issue> Apply(IQueryable<Issue> issues, IssueFilterQuery query)
    {
        var repoIds = Split(query.RepoIds).Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToArray();
        if (repoIds.Length > 0)
            issues = issues.Where(i => repoIds.Contains(i.RepositoryId));

        var labels = Split(query.Labels).Select(l => l.ToLowerInvariant()).Distinct().ToArray();
        if (labels.Length > 0)
            issues = issues.Where(i => i.Labels.Any(l => labels.Contains(l.Name.ToLower())));

        if (query.HideBots == true)
            issues = issues.Where(i => !i.AuthorIsBot);

        var text = query.Q?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var pattern = "%" + text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            var digits = text.StartsWith('#') ? text[1..] : text;
            issues = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? issues.Where(i => i.Number == number || EF.Functions.ILike(i.Title, pattern, @"\"))
                : issues.Where(i => EF.Functions.ILike(i.Title, pattern, @"\"));
        }

        return issues;
    }
}

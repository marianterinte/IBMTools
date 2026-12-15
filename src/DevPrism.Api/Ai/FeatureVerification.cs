// Spec: Documentation V2.0/04-design-si-livrare.md. Only fixed runner checks can attest acceptance criteria.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Matches only isolated behaviors explicitly exercised by the selected profile, never compound criteria.</summary>
    internal static CriterionEvidence[] CriterionCoverage(string[] criteria, string? profile, DotNetReactBootstrap.Result? run)
    {
        var tested = run is { Status: "Passed" } && GitHubRepoReader.ValidCommit(run.Commit) ? run.Commit : null;
        return criteria.Select(criterion =>
        {
            var text = NormalizeChat(criterion).Trim().TrimEnd('.');
            var check = profile switch
            {
                DotNetReactBootstrap.CreateDishChecks when BlankNameCriterion().IsMatch(text) => "CreateDish API · blank name returns 400",
                DotNetReactBootstrap.DeleteDishChecks when MissingDishCriterion().IsMatch(text) => "DeleteDish API · missing dish returns 404",
                _ => null,
            };
            if (check is not null)
                return tested is null ? new CriterionEvidence("Not verified", check, null) : new("Automated check passed", check, tested);
            return new CriterionEvidence("Manual verification required", "No configured check covers this exact criterion.", null);
        }).ToArray();
    }

    [GeneratedRegex(@"^(?:post /api/dishes returns 400 for (?:a )?blank (?:dish )?name|post /api/dishes returneaza 400 pentru (?:un )?nume gol)$", RegexOptions.NonBacktracking)]
    private static partial Regex BlankNameCriterion();

    [GeneratedRegex(@"^(?:delete /api/dishes/\{id\} returns 404 for (?:a )?missing dish|delete /api/dishes/\{id\} returneaza 404 pentru (?:un )?preparat inexistent)$", RegexOptions.NonBacktracking)]
    private static partial Regex MissingDishCriterion();

    internal sealed record CriterionEvidence(string Status, string Detail, string? Commit);
}

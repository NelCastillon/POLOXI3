using System.Text.RegularExpressions;

namespace Ams.Knowledge.Application.Features.Knowledge;

public static class GuideSearch
{
    public static string[] Terms(string question) => Regex.Split(question.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
        .Where(t => t.Length > 1 && t is not ("the" or "an" or "how" or "what" or "when" or "is" or "are" or "am" or "my" or "why" or "do" or "does" or "can" or "cannot" or "cant" or "to" or "for" or "on" or "of" or "and" or "in" or "it" or "with" or "where" or "stuck" or "need" or "missing" or "not" or "get" or "should" or "me" or "help"))
        .Distinct().ToArray();

    public static int Score(WorkflowGuideStepDto s, string[] terms)
    {
        var action = $"{s.StepTitle} {s.ActionLabel} {s.StepCode}";
        var subject = $"{s.WorkflowCode} {s.ModuleDisplayName} {s.EntityNames} {s.ModuleCode} {s.PageName} {s.StageName} {s.SearchKeywords} {s.FromStatusCode} {s.ToStatusCode}";
        var detail = $"{s.StepDescription} {s.ValidationRequirements} {s.ExpectedResult} {s.AlternatePath} {s.NextUserMove} {s.PageRoute} {s.NavigationRoute}";
        int score = 0, hits = 0;
        foreach (var term in terms)
        {
            var word = term.Length > 4 && term.EndsWith('s') && !term.EndsWith("ss", StringComparison.Ordinal) ? term[..^1] : term;
            int weight = action.Contains(word, StringComparison.OrdinalIgnoreCase) ? 8
                : subject.Contains(word, StringComparison.OrdinalIgnoreCase) ? 5
                : detail.Contains(word, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            if (weight > 0) hits++;
            score += weight;
        }
        if (hits * 2 < terms.Length) return 0;
        var exactTitle = terms.Length > 0 && s.StepTitle.Contains(string.Join(' ', terms), StringComparison.OrdinalIgnoreCase);
        return hits * 100 + score + (exactTitle ? 10 : 0);
    }
}

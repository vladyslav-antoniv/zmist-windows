using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.FileIngestion;

/// <summary>
/// File modes under the «reads in full» budget (1.0 spec §3.5). Files the user switched keep their
/// mode; the rest read in full while the budget allows, in the order they were added. A file with
/// no counted weight yet is «searched»: nothing goes into the cache on a guess.
/// </summary>
public static class FileModePlanner
{
    /// <param name="Weight">Enabled pages only; null until counted.</param>
    public sealed record Candidate(long FileId, int? Weight, ReadingMode? UserChoice);

    public abstract record SwitchCheck
    {
        private SwitchCheck()
        {
        }

        public sealed record Fits : SwitchCheck;

        /// <summary>Tokens the user must free (switch off pages or other files).</summary>
        public sealed record Refused(int NeedToFree) : SwitchCheck;

        public sealed record NotCounted : SwitchCheck;
    }

    /// <summary>Candidates in the order added.</summary>
    public static Dictionary<long, ReadingMode> Plan(IReadOnlyList<Candidate> candidates, int budget)
    {
        var modes = new Dictionary<long, ReadingMode>();
        var left = budget;
        foreach (var candidate in candidates.Where(candidate => candidate.UserChoice == ReadingMode.ReadsInFull))
        {
            modes[candidate.FileId] = ReadingMode.ReadsInFull;
            left -= candidate.Weight ?? 0;
        }
        foreach (var candidate in candidates.Where(candidate => candidate.UserChoice != ReadingMode.ReadsInFull))
        {
            if (candidate.UserChoice == ReadingMode.Searched)
            {
                modes[candidate.FileId] = ReadingMode.Searched;
            }
            else if (candidate.Weight is { } weight && weight <= left)
            {
                modes[candidate.FileId] = ReadingMode.ReadsInFull;
                left -= weight;
            }
            else
            {
                modes[candidate.FileId] = ReadingMode.Searched;
            }
        }
        return modes;
    }

    /// <summary>Whether the user may switch a file to «reads in full».</summary>
    public static SwitchCheck CheckSwitchToFull(long fileId, IReadOnlyList<Candidate> candidates, int budget)
    {
        if (candidates.FirstOrDefault(candidate => candidate.FileId == fileId) is not { Weight: { } weight })
        {
            return new SwitchCheck.NotCounted();
        }
        var current = Plan(candidates, budget);
        var taken = candidates.Where(candidate => candidate.FileId != fileId && current.GetValueOrDefault(candidate.FileId) == ReadingMode.ReadsInFull)
            .Sum(candidate => candidate.Weight ?? 0);
        var left = budget - taken;
        return weight <= left ? new SwitchCheck.Fits() : new SwitchCheck.Refused(weight - left);
    }

    /// <summary>How a file's weight compares to the budget, for screens and tests.</summary>
    public enum WeightClass
    {
        /// <summary>Fits next to others (under a fifth of the budget).</summary>
        Light,
        /// <summary>Fits alone.</summary>
        Medium,
        /// <summary>Larger than the whole budget: always «searched».</summary>
        Heavy,
    }

    public static WeightClass WeightClassOf(int weight) =>
        weight > Budgets.ReadsInFullTokens ? WeightClass.Heavy : weight * 5 <= Budgets.ReadsInFullTokens ? WeightClass.Light : WeightClass.Medium;
}

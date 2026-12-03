namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// R1: pure, unit-tested face-match decision logic, extracted so the
/// gallery's hot loop stays allocation-light while the POLICY (threshold +
/// second-best margin + review band) is testable without models or images.
///
/// Open-set identification rule: a match is accepted only when the best
/// similarity clears the threshold AND leads the best DIFFERENT person by
/// at least the margin. Two enrolled lookalikes hovering near the
/// threshold therefore produce Unknown (fail-closed) instead of whichever
/// one is 0.001 ahead - the classic gate misidentification source.
/// </summary>
public static class FaceMatcher
{
    public readonly record struct TopTwo(
        int? BestPersonId,
        double BestSimilarity,
        // Best similarity among templates belonging to a DIFFERENT person
        // than BestPersonId. 0 when the gallery has one (or zero) persons.
        double SecondBestDistinctSimilarity);

    public readonly record struct Decision(
        bool IsMatch,
        // True for scores worth a human look: inside the review band, or
        // above the accept threshold but rejected by the margin rule.
        bool ReviewCandidate);

    /// <summary>
    /// Single pass over (personId, similarity) pairs keeping the best
    /// overall and the best belonging to a different person. Multiple
    /// templates of the SAME person never count against each other.
    /// </summary>
    public static TopTwo ScanTopTwoDistinct(IEnumerable<(int PersonId, double Similarity)> scores)
    {
        int? bestId = null;
        double best = 0;
        double secondDistinct = 0;

        foreach (var (personId, sim) in scores)
        {
            if (bestId == null)
            {
                bestId = personId;
                best = sim;
                continue;
            }

            if (personId == bestId.Value)
            {
                if (sim > best) best = sim;
                continue;
            }

            if (sim > best)
            {
                // New leader from a different person: old leader becomes
                // the distinct runner-up.
                secondDistinct = best;
                bestId = personId;
                best = sim;
            }
            else if (sim > secondDistinct)
            {
                secondDistinct = sim;
            }
        }

        return new TopTwo(bestId, best, secondDistinct);
    }

    /// <summary>
    /// margin &lt;= 0 disables the margin rule (legacy top-1 behavior);
    /// reviewThreshold &lt;= 0 disables review flagging.
    /// </summary>
    public static Decision Decide(
        in TopTwo top, double threshold, double margin, double reviewThreshold)
    {
        if (top.BestPersonId == null)
            return new Decision(false, false);

        bool clearsThreshold = top.BestSimilarity >= threshold;
        bool clearsMargin =
            margin <= 0 ||
            top.SecondBestDistinctSimilarity <= 0 ||
            (top.BestSimilarity - top.SecondBestDistinctSimilarity) >= margin;

        if (clearsThreshold && clearsMargin)
            return new Decision(true, false);

        bool review =
            reviewThreshold > 0 &&
            top.BestSimilarity >= reviewThreshold &&
            // Either a borderline score below accept, or an ambiguous
            // above-accept score the margin refused.
            (!clearsThreshold || !clearsMargin);

        return new Decision(false, review);
    }
}

namespace TSKDetail.Core;

public sealed class ClientWeakSkillPrediction
{
    internal ClientWeakSkillPrediction(long maximum, ClientDamagePrediction reduction, ClientDamagePrediction remaining,
        double breakProbability, string breakEffectIssue, (long Minimum, long Maximum)? beforeFloor = null)
    {
        Maximum = maximum;
        Reduction = reduction;
        Remaining = remaining;
        BreakProbability = breakProbability;
        BreakEffectIssue = breakEffectIssue;
        BeforeFloor = beforeFloor;
    }

    // For a shared HP floor the preceding normal and the EX compete for the same HP.
    // A follower must subtract the EX's uncut range, not the independently clipped total.
    internal (long Minimum, long Maximum)? BeforeFloor { get; }
    public long Maximum { get; }
    public ClientDamagePrediction Reduction { get; }
    public ClientDamagePrediction Remaining { get; }
    public double BreakProbability { get; }
    public string BreakEffectIssue { get; }
}

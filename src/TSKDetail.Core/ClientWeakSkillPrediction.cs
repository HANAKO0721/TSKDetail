namespace TSKDetail.Core;

public sealed class ClientWeakSkillPrediction
{
    internal ClientWeakSkillPrediction(long maximum, ClientDamagePrediction reduction, ClientDamagePrediction remaining,
        double breakProbability, string breakEffectIssue)
    {
        Maximum = maximum;
        Reduction = reduction;
        Remaining = remaining;
        BreakProbability = breakProbability;
        BreakEffectIssue = breakEffectIssue;
    }

    public long Maximum { get; }
    public ClientDamagePrediction Reduction { get; }
    public ClientDamagePrediction Remaining { get; }
    public double BreakProbability { get; }
    public string BreakEffectIssue { get; }
}

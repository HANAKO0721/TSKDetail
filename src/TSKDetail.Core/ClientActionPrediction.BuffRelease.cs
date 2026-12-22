namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    private static bool IsEnemyBuffRelease(SkillEffectDefinition effect)
        => effect is { Type: 701, Target: 2 or 4, Apply: 1, ApplyRate: >= 0 };

    private static double EnemyBuffReleaseProbability(SkillEffectDefinition effect, int fraction)
        // 13C3D7C accepts a roll equal to ApplyRate. The random upper bound is exclusive.
        => Math.Min(effect.ApplyRate + 1, fraction) / (double)fraction;

    private static bool TryProjectEnemyBuffRelease(ActorSnapshot recipient, out ActorSnapshot projected,
        out bool removesBarrier, out string issue)
    {
        projected = recipient;
        removesBarrier = false;
        issue = "";
        bool clearsSubAttribute = false;
        List<EffectSnapshot>? remaining = null;
        for (int index = 0; index < recipient.ActiveEffects.Count; index++)
        {
            EffectSnapshot active = recipient.ActiveEffects[index];
            if (active.Type == 347)
            {
                issue = "目标的增益解除屏障次数尚待结算";
                return false;
            }

            if (active.Type is >= 300 and < 400 or >= 30000 and < 40000)
            {
                if (active.Values.Length < 4)
                {
                    issue = "目标的增益解除标志尚未取得";
                    return false;
                }
                if (active.Values[3] == 1)
                {
                    remaining ??= recipient.ActiveEffects.Take(index).ToList();
                    removesBarrier |= active.Type is 308 or 318 or 354 or 395;
                    clearsSubAttribute |= active.Type == 367;
                    continue;
                }
            }

            remaining?.Add(active);
        }
        if (remaining is null)
            return true;

        // D3E560 clears the team barrier and the Note's subattribute as separate native references.
        projected = recipient.WithActiveEffects(remaining,
            clearsSubAttribute ? new AttributeSnapshot() : recipient.AttributeState);
        return true;
    }
}

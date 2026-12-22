namespace TSKDetail.Core;

public sealed class TeamRaceMemberSnapshot
{
    public int BaseRace { get; set; }
    public int? MainAttribute { get; set; }
    public int? AdditionalAttribute { get; set; }
    public bool? MatchesAllAttributes { get; set; }
    public int? AdditionalRace { get; set; }
    public bool? MatchesAllRaces { get; set; }
}

public static class ClientAdditionalStats
{
    /// <summary>Reproduces GetBaseExGaugeRate with the active mode's Value2.</summary>
    public static int? CalculateBaseExGain(ActorSnapshot actor, int battleRateFraction)
    {
        EffectSnapshot? mode = actor.ActiveEffects.LastOrDefault(effect => effect.Type == 720);
        if (mode is null && actor.IsModeAlt)
            mode = actor.ActiveEffects.LastOrDefault(effect => effect.Type == 717);

        int basis = actor.Unit.ExGain;
        if (mode is null)
            return basis;
        if (battleRateFraction <= 0 || mode.Values.Length < 2)
            return null;

        float addition = basis * (float)((double)mode.Values[1] / battleRateFraction);
        return basis + (int)Math.Ceiling(addition);
    }

    /// <summary>Returns the actor parameter used by the ordinary EX gain calculation.</summary>
    public static int? CalculateEffectiveExGain(ActorSnapshot actor, int battleRateFraction)
    {
        int? basis = CalculateBaseExGain(actor, battleRateFraction);
        if (!basis.HasValue)
            return null;

        int adjustment = 0;
        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            switch (effect.Type)
            {
                case 339: // ExRateUp
                case 433: // ExRateDown
                case 30046: // ExRateUpSpecific
                    if (effect.Values.Length == 0)
                        return null;
                    adjustment += effect.Type == 433 ? -effect.Values[0] : effect.Values[0];
                    break;
                case 370: // ExRateUpAllyCount
                case 30019: // ExRateUpAttrOut
                case 30044: // ExRateUpSkillCount
                case 30053: // ExRateUpAllyBit
                    adjustment += effect.SkillEffectValue;
                    break;
            }
        }

        // CaluculationSkillGauge, GameAssembly RVA E945D8.
        return Math.Max(0, basis.Value + Math.Min(300, adjustment));
    }

    /// <summary>Reproduces GetWeight. Race counts come from the complete team note list.</summary>
    public static int? CalculateWeight(ActorSnapshot actor, int battleRateFraction,
        IReadOnlyList<TeamRaceMemberSnapshot>? teamRaceMembers, out string reason)
    {
        reason = "";
        int adjustment = 0;
        foreach (EffectSnapshot effect in actor.ActiveEffects)
        {
            switch (effect.Type)
            {
                case 303: // WaitUp
                case 403: // WaitDown
                    if (effect.Values.Length == 0)
                    {
                        reason = "重量效果缺少原始值";
                        return null;
                    }

                    adjustment += effect.Type == 403 ? -effect.Values[0] : effect.Values[0];
                    break;
                case 323: // WaitUpType
                case 328: // WaitUpTypeOut
                    adjustment += effect.SkillEffectValue;
                    break;
                case 343: // WaitUpRace
                    if (effect.Values.Length < 2)
                    {
                        reason = "种族重量效果缺少条件或原始值";
                        return null;
                    }

                    if (teamRaceMembers is null)
                    {
                        reason = "重量效果所需的完整队伍种族尚未取得";
                        return null;
                    }

                    int? count = CountMatchingRace(teamRaceMembers, effect.Values[1]);
                    if (!count.HasValue)
                    {
                        reason = "重量效果所需的场地全种族判定尚未取得";
                        return null;
                    }

                    adjustment += effect.Values[0] * count.Value;
                    break;
            }
        }

        int basis = actor.Unit.Weight;
        if (adjustment == 0)
            return Math.Clamp(basis, 1, 999);
        if (battleRateFraction <= 0)
        {
            reason = "战斗修正分母尚未取得";
            return null;
        }

        float addition = basis * (float)((double)adjustment / battleRateFraction);
        float weight = basis + addition;
        return Math.Clamp((int)Math.Ceiling(weight), 1, 999);
    }

    internal static int? CountMatchingRace(IReadOnlyList<TeamRaceMemberSnapshot>? members, int race)
    {
        if (members is null)
            return null;

        int count = 0;
        foreach (TeamRaceMemberSnapshot member in members)
        {
            if (member.BaseRace == race || member.AdditionalRace == race || member.MatchesAllRaces == true)
                count++;
            else if (!member.MatchesAllRaces.HasValue)
                return null;
        }
        return count;
    }
}

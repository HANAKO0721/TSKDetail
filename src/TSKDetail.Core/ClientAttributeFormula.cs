using static TSKDetail.Core.ClientDamageFormula;

namespace TSKDetail.Core;

public static class ClientAttributeFormula
{
    private static readonly int[] AdvantageEffectOrder = { 2000, 3003, 2019, 2024, 2022, 2023 };

    public static int? ResolveCompatibility(
        BattleSnapshot battle, ActorSnapshot attacker, ActorSnapshot target, bool isPlayerAttack)
    {
        if (attacker.ActiveEffects.Any(effect => effect.Type == 30006)
            || target.ActiveEffects.Any(effect => effect.Type == 417))
            return battle.Calculation.AttributeOffsets.Count > 1 ? 1 : null;
        if (attacker.Unit.Attribute == 9 || target.Unit.Attribute == 9)
            return battle.Calculation.AttributeOffsets.Count > 0 ? 0 : null;

        IReadOnlyList<int[]> matrix = isPlayerAttack
            ? battle.Calculation.PlayerAbilityCompatibilities
            : battle.Calculation.EnemyAbilityCompatibilities;
        int row = target.Unit.Attribute - 1;
        int column = attacker.Unit.Attribute - 1;
        if (row < 0 || row >= matrix.Count || column < 0 || column >= matrix[row].Length)
            return null;
        int compatibility = matrix[row][column];
        return compatibility >= 0 && compatibility < battle.Calculation.AttributeOffsets.Count ? compatibility : null;
    }

    public static bool TryCalculateAttributeMultiplier(
        BattleSnapshot battle, ActorSnapshot attacker, bool isPlayerAttack, int compatibility, int beforeRush,
        out float multiplier, out string issue)
    {
        TeamSnapshot team = isPlayerAttack ? battle.PlayerTeam : battle.EnemyTeam;
        return TryCalculateAttributeMultiplier(battle, attacker, isPlayerAttack, compatibility, beforeRush,
            attacker.MajestyCount, team.ElementalBrandLevel, out multiplier, out issue);
    }

    internal static bool TryCalculateAttributeMultiplier(
        BattleSnapshot battle, ActorSnapshot attacker, bool isPlayerAttack, int compatibility, int beforeRush,
        int? majestyCount, int? brandLevel, out float multiplier, out string issue)
    {
        var calculation = battle.Calculation;
        var team = isPlayerAttack ? battle.PlayerTeam : battle.EnemyTeam;
        multiplier = 0;
        issue = "";
        if (compatibility < 0 || compatibility >= calculation.AttributeOffsets.Count)
            return Missing("当前属性倍率尚未取得", out issue);

        multiplier = calculation.AttributeOffsets[compatibility];
        if (compatibility != 1)
            return true;
        int divisor = calculation.CorrectionDivisor;
        if (divisor <= 0)
            return Missing("当前属性修正分母尚未取得", out issue);

        foreach (int type in AdvantageEffectOrder)
        {
            foreach (EffectSnapshot effect in attacker.ActiveEffects)
            {
                if (effect.Type != type)
                    continue;
                if (!TryGetAdvantageRate(battle, team, effect, beforeRush, out int rate, out issue)) return false;
                multiplier += BattleRate(rate, divisor);
            }
        }

        EffectSnapshot? majesty = attacker.ActiveEffects.FirstOrDefault(effect => effect.Type == 30020);
        if (majesty is not null)
        {
            if (majestyCount is not int count || majesty.Values.Length < 5 || majesty.Values[1] == 0)
                return Missing("Majesty 的当前计数或倍率参数尚未完整取得", out issue);
            int[] values = majesty.Values;
            int stage = Math.Min(count / values[1], values[4] - 1);
            multiplier += BattleRate(values[0] + stage * values[2], divisor);
        }

        int[]? brand = team.FirstElementalBrandValues;
        if (brand is null)
        {
            // Order matters only when a brand exists. The reader maps an unavailable
            // effect list to an empty array, so require a populated list on EVERY Note.
            var roster = isPlayerAttack ? battle.Players : battle.Enemies;
            if (team.RaceMembers?.Count == roster.Count && roster.Count > 0 &&
                roster.All(p => p.ActiveEffects.Count > 0 && p.ActiveEffects.All(e => e.Type != 5000)))
                return true;
            return Missing("队伍 5000 的有序效果列表尚未取得", out issue);
        }
        if (brand.Length != 0)
        {
            if (brand.Length < 2 || brandLevel is not int level)
                return Missing("队伍 5000 的层级或倍率尚未完整取得", out issue);
            multiplier += BattleRate(brand[0] + (level - 1) * brand[1], divisor);
        }
        return true;
    }

    internal static bool? MatchesActorAttribute(ActorSnapshot actor, int attribute, bool mainOnly)
    {
        if (actor.Unit.Attribute == attribute)
            return true;
        if (mainOnly)
            return false;
        if ((actor.StarPowerMask & 1) != 0 || actor.ActiveEffects.Any(effect => effect.Type == 30006))
            return true;
        return actor.AttributeState is null ? null : actor.AttributeState.AdditionalAttribute == attribute;
    }

    public static float CalculateRushMultiplier(
        CalculationParameters calculation, ActorSnapshot attacker, int rushForHit, int currentRush)
    {
        if (rushForHit == 0)
            return 1f;

        int percentage = 0;
        int overRush = 0;
        int additive = 0;
        foreach (EffectSnapshot effect in attacker.ActiveEffects)
        {
            switch (effect.Type)
            {
                case 2002:
                    percentage += effect.Values[0];
                    break;
                case 30043 when currentRush > 100:
                    overRush = Math.Min(overRush + (currentRush - 100) * effect.Values[0], effect.Values[1]);
                    break;
                case 3000:
                    additive += effect.Values[0];
                    break;
            }
        }
        return ClientStatFormula.CalculateRushMultiplier(rushForHit, calculation.RushBaseRate,
            calculation.RushCorrections, percentage + overRush, additive, calculation.CorrectionDivisor);
    }

    internal static int? ProjectElementalBrandLevelAfterNormal(TeamSnapshot team, ActorSnapshot attacker)
    {
        if (team.FirstElementalBrandValues is not { Length: > 0 })
            return team.ElementalBrandLevel;
        if (team.ElementalBrandLevel is not int level || team.ElementalBrandProgress is not { } progress
            || progress.OwnerLanes.Count == 0)
            return null;

        var fragments = new List<int>(progress.Fragments);
        foreach (int ownerLane in progress.OwnerLanes)
        {
            if (progress.MaxLevel > 0 && level >= progress.MaxLevel)
                break;
            int attribute = ownerLane == attacker.Lane || attacker.Unit.Attribute == 0 ? 6 : attacker.Unit.Attribute;
            if (attribute == 6 || !fragments.Contains(attribute))
                fragments.Add(attribute);
            if (fragments.Count < progress.FragmentGoal)
                continue;
            level++;
            fragments.Clear();
        }
        return level;
    }

    // Both the formula and the effect list refer to the same pre-hit RUSH and Sister count.
    internal static bool TryGetAdvantageRate(BattleSnapshot battle, TeamSnapshot team, EffectSnapshot effect, int rush,
        out int rate, out string issue)
    {
        var values = effect.Values;
        rate = 0;
        issue = "";
        if (values.Length < (effect.Type is 2019 or 2023 or 2024 ? 3 : 1))
            return Missing($"属性修正 {effect.Type} 的原始值尚未完整取得", out issue);
        rate = values[0];
        switch (effect.Type)
        {
            case 2019:
                rate = Math.Min(rate + values[1] * rush, values[2]);
                break;
            case 2024:
                int? owner = effect.SourceSisterId ?? effect.SourceUnitId;
                int? uses = battle.Sisters.FirstOrDefault(s => s.Unit.Id == owner)?.SkillUses ?? effect.SisterUses;
                if (uses is null)
                    return Missing("属性修正 2024 的来源 Sister 发动次数尚未取得", out issue);
                rate = Math.Min(values[2], rate + Math.Max(0, uses.Value - 1) * values[1]);
                break;
            case 2022:
                if (CountMainAttributes(team.RaceMembers) is not int attributes)
                    return Missing("属性修正 2022 的完整主属性人数尚未取得", out issue);
                rate *= attributes;
                break;
            case 2023:
                if (CountAttributeOrRace(team.RaceMembers, values[1], values[2]) is not int count)
                    return Missing("属性修正 2023 的队伍属性与种族条件尚未完整取得", out issue);
                rate *= count;
                break;
        }
        return true;
    }

    private static int? CountMainAttributes(IReadOnlyList<TeamRaceMemberSnapshot>? members)
    {
        if (members is null)
            return null;
        var attributes = new HashSet<int>();
        foreach (TeamRaceMemberSnapshot member in members)
        {
            if (member.MainAttribute is not int attribute)
                return null;
            attributes.Add(attribute);
        }
        return Math.Min(6, attributes.Count);
    }

    internal static int? CountAttributeOrRace(IReadOnlyList<TeamRaceMemberSnapshot>? members, int attribute, int race)
    {
        if (members is null)
            return null;
        int count = 0;
        foreach (TeamRaceMemberSnapshot member in members)
        {
            bool matches = member.MainAttribute == attribute || member.AdditionalAttribute == attribute
                || member.MatchesAllAttributes == true || member.BaseRace == race || member.AdditionalRace == race
                || member.MatchesAllRaces == true;
            if (matches)
                count++;
            else if (!member.MainAttribute.HasValue || !member.MatchesAllAttributes.HasValue || !member.MatchesAllRaces.HasValue)
                return null;
        }
        return count;
    }

    private static bool Missing(string text, out string issue)
    {
        issue = text;
        return false;
    }
}

namespace TSKDetail.Core;

public static class ClientFlameWorldFormula
{
    /// <summary>Returns the Flame World contribution to the defender's second damage-rate stage.</summary>
    public static bool TryCalculateDamageRate(BattleSnapshot battle, ActorSnapshot attacker, ActorSnapshot defender,
        bool isPlayerAttack, out int rate, out string reason, TeamSnapshot? defendingTeamAtHit = null)
    {
        rate = 0;
        reason = "";
        TeamSnapshot defendingTeam = defendingTeamAtHit ?? (isPlayerAttack ? battle.EnemyTeam : battle.PlayerTeam);
        if (defendingTeam.HasFlameWorld == false)
            return true;
        if (defendingTeam.HasFlameWorld != true)
            return Missing("防守方焔界状态尚未取得", out reason);
        if (defendingTeam.FlameWorld?.Values is not { Length: >= 5 } values)
            return Missing("防守方焔界参数尚未取得", out reason);

        // GetDamageRateValue includes the boundary and reads the defender's actual position.
        if (defender.RemainingNotes < values[0] || values[4] == 0)
            return true;

        bool matches = attacker.Unit.Attribute == values[1] || attacker.AttributeState?.AdditionalAttribute == values[1]
            || attacker.ActiveEffects.Any(effect => effect.Type == 30006)
            || attacker.Unit.Camp == values[2] || attacker.RaceState?.AdditionalRace == values[2];
        int fieldTarget = isPlayerAttack ? 1 : 2;
        if (!matches && battle.FieldEffects?.Any(field => field.Type == 1008 && field.TargetType == fieldTarget) != false)
        {
            if (attacker.Unit.Affiliations is not { } affiliations)
                return Missing("焔界承伤判定所需的攻击者所属尚未取得", out reason);
            if (affiliations.Any(affiliation => affiliation > 0))
            {
                if (!ClientFieldEffects.TryGetApplicableFields(battle, attacker, isPlayerAttack, new[] { 1008 },
                    out var fields, out reason))
                    return false;

                matches = fields.Any(field => field.Values.Length > 0 && (field.Values[0] & 3) != 0);
                if (!matches && fields.Any(field => field.Values.Length == 0))
                    return Missing("焔界承伤判定所需的场地属性种族标志尚未取得", out reason);
            }
        }

        if (!matches)
        {
            if (attacker.AttributeState is null || attacker.RaceState is null)
                return Missing("焔界承伤判定所需的攻击者属性或种族尚未取得", out reason);
            return true;
        }

        if (defendingTeam.FlameWorldInsideCount is not int insideCount)
            return Missing("防守方焔界内人数尚未完整取得", out reason);

        rate = values[4] * insideCount;
        return true;
    }

    internal static int? GetInsideCount(TeamSnapshot team)
        => team.HasFlameWorld == false ? 0 : team.FlameWorldInsideCount;

    private static bool Missing(string text, out string reason)
    {
        reason = text;
        return false;
    }
}

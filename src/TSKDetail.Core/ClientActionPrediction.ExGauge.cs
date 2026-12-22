namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    internal static bool TryProjectExAtSkillStart(BattleSnapshot battle, ActorSnapshot actor, int divisor,
        out int effectiveEx, out string issue, int? rushAfterNormal = null)
    {
        effectiveEx = 0;
        issue = "";
        TeamSnapshot team = battle.PlayerTeam;
        if (team.MaxEx <= 0 || ClientAdditionalStats.CalculateEffectiveExGain(actor, divisor) is not int exGainStat)
        {
            issue = "技能施放前的 EX 上限或普攻回能参数尚未取得";
            return false;
        }

        bool charged = (actor.NoteStatus & 6) != 0;
        // SKILL_GAUGE_UP_VALUE[NormalAttack] is 40. ChargeAttack uses the unit's coefficient.
        if (!charged && battle.Calculation.SkillGaugeGains is { Length: 0 })
        {
            issue = "回能表缺少普攻项";
            return false;
        }
        int coefficient = charged ? actor.Unit.ChargeAttackExRate : battle.Calculation.SkillGaugeGains?[0] ?? 40;
        int normalGain = (int)Math.Ceiling(coefficient * (1f + (exGainStat - 50f) / 150f));
        if (charged)
            normalGain += actor.ActiveEffects.Where(effect => effect.Type == 3013).Sum(effect => effect.Values[0]);

        if (!TryApplyExGainFields(battle, actor, true, charged ? 2 : 0, divisor, normalGain, out normalGain, out issue))
            return false;

        // Ordinary gain fills the main bar only. Existing subgauges are spent as part of the skill cost.
        int rushEx = 0;
        if (rushAfterNormal is int advanced && advanced > team.Rush &&
            !TryRushEnergy(battle, advanced, false, out rushEx, out issue)) return false;
        int mainEx = Math.Min(team.MaxEx, team.Ex + rushEx + ApplyExSendReduction(actor, normalGain, divisor));
        effectiveEx = mainEx + 100 * (team.SkillSubEx + team.FieldSubEx);
        return true;
    }

    private static bool TryProjectEnemyExAfterNormal(BattleSnapshot battle, ActorSnapshot target, int divisor,
        int counterExGain, out int enemyEx, out string issue) =>
        TryCreditEnemyEx(battle, target, divisor, 5, 1, counterExGain, out enemyEx, out issue);

    private static bool TryCreditEnemyEx(BattleSnapshot battle, ActorSnapshot target, int divisor,
        int eventId, int packets, int counterExGain, out int enemyEx, out string issue)
    {
        enemyEx = 0;
        issue = "";
        TeamSnapshot team = battle.EnemyTeam;
        if (team.MaxEx <= 0 || ClientAdditionalStats.CalculateEffectiveExGain(target, divisor) is not int exGainStat)
        {
            issue = "敌方普通承伤回能的 EX 上限或参数尚未取得";
            return false;
        }

        // The defender receives one gain per packet. NormalDamage is 5, SkillDamage is 8.
        if (battle.Calculation.SkillGaugeGains?.Length <= eventId)
        {
            issue = $"回能表缺少受击事件 {eventId}";
            return false;
        }
        int coefficient = battle.Calculation.SkillGaugeGains?[eventId] ?? 15;
        if (target.Unit.Role == 3 && eventId is 5 or 8 && target.DefenceCorrection is { } defence)
            coefficient += defence.TakenDamageExGaugeIncrease;
        int gain = (int)Math.Ceiling(coefficient * (1f + (exGainStat - 50f) / 150f));
        if (!TryApplyExGainFields(battle, target, false, eventId, divisor, gain, out gain, out issue))
            return false;
        // 4229B5 sends the defending Note's locked gain after a normal even if its shield blocked the packet.
        // A 713 barrier response has already sent its separate increment from the shield's caster.
        enemyEx = Math.Min(team.MaxEx, team.Ex + counterExGain + packets * ApplyExSendReduction(target, gain, divisor));
        return true;
    }

    private static int ApplyExSendReduction(ActorSnapshot source, int gain, int divisor)
    {
        // D38CE9 uses the strongest 503 and D38D66 rounds its deduction for this individual gain.
        int rate = source.ActiveEffects.Where(effect => effect.Type == 503)
            .Select(effect => effect.Values.ElementAtOrDefault(0)).DefaultIfEmpty(0).Max();
        return Math.Max(0, gain - (int)Math.Ceiling(gain * (float)((double)rate / divisor)));
    }

    private static bool TryApplyExGainFields(BattleSnapshot battle, ActorSnapshot recipient, bool isPlayer,
        int eventId, int divisor, int gain, out int adjustedGain, out string issue)
    {
        adjustedGain = 0;
        if (battle.Calculation.SkillGaugeBits?.Length <= eventId)
        {
            issue = $"回能表缺少事件 {eventId} 的场地掩码";
            return false;
        }
        int eventBit = battle.Calculation.SkillGaugeBits?[eventId] ?? (1 << eventId);
        if (!ClientFieldEffects.TryGetApplicableFields(battle, recipient, isPlayer,
                eventId is 0 or 2 ? new[] { 6, 1004 } : new[] { 1004 }, out var fields, out issue))
            return false;
        int gainRate = 0;
        foreach (FieldEffectSnapshot field in fields)
        {
            if (field.Type == 6)
            {
                gainRate -= field.Values[0];
                continue;
            }
            if (field.Values.Length < 2)
            {
                issue = "技能施放前的场地回能参数尚未取得";
                return false;
            }
            if ((field.Values[1] & eventBit) != 0)
                gainRate += field.Values[0];
        }
        adjustedGain = Math.Max(0, gain + (int)Math.Ceiling(gain * (float)((double)gainRate / divisor)));
        return true;
    }
}

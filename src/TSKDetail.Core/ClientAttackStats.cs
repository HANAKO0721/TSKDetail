namespace TSKDetail.Core;

// Shared panel inputs for a command and each of its projected hits. Only live registrations
// are summed here. An effect created by the current action is evaluated at its grant point.
internal readonly struct ClientAttackStats
{
    private static readonly int[] PanelFields = { 3, 4, 7, 9, 1001, 1002, 1008, 1010 };
    private static readonly int[] BaseFields = { 4, 1001, 1008 };
    internal int BaseAttack { get; }
    internal int CtAdjustment { get; }
    internal int CtLimit { get; }
    private readonly int reference;
    private readonly int missingHp;
    private readonly int chargeRate;
    private readonly int criticalRate;
    private readonly bool noCritical;
    private readonly int divisor;

    private ClientAttackStats(int attack, int reference, int missingHp, int divisor, IReadOnlyList<FieldEffectSnapshot> fields)
    {
        BaseAttack = attack;
        this.reference = reference;
        this.missingHp = missingHp;
        this.divisor = divisor;
        chargeRate = ClientFieldEffects.Sum(fields, 1002);
        criticalRate = ClientFieldEffects.Sum(fields, 1010);
        noCritical = fields.Any(f => f.Type == 9);
        CtAdjustment = ClientFieldEffects.Sum(fields, 3, 1);
        CtLimit = ClientFieldEffects.Sum(fields, 7);
    }

    private static int BaseRate(IReadOnlyList<FieldEffectSnapshot> fields) =>
        ClientFieldEffects.Sum(fields, 1001) - ClientFieldEffects.Sum(fields, 4) + ClientFieldEffects.Sum(fields, 1008, 1);

    internal static bool TryRead(BattleSnapshot battle, ActorSnapshot actor, bool player,
        out ClientAttackStats stats, out string issue)
    {
        stats = default;
        int divisor = battle.Calculation.CorrectionDivisor;
        if (divisor <= 0) { issue = "战斗参数尚未取得"; return false; }
        if (!ClientFieldEffects.TryGetApplicableFields(battle, actor, player, PanelFields, out var fields, out issue))
            return false;
        int attack = actor.ObservedPanel?.BaseAttack ?? ClientStatFormula.CalculateBaseAttack(actor, divisor, BaseRate(fields));
        int reference = 0, missing = 0;
        foreach (var effect in actor.ActiveEffects)
        {
            if (effect.Type == 902)
            {
                TeamSnapshot other = player ? battle.EnemyTeam : battle.PlayerTeam;
                if (other.MaxHp <= 0) { issue = "损血增攻需要对方最大 HP"; return false; }
                missing += ClientStatFormula.CalculateMissingHpAttackAddition(attack, effect.Values[0], other.Hp, other.MaxHp, divisor);
            }
            if (effect.Type != 337) continue;
            int sourceBase;
            if (effect.ReferenceBaseAttack is int observed) sourceBase = observed;
            else
            {
                var sources = battle.Players.Concat(battle.Enemies).Where(a =>
                    a.Unit.Id == effect.SourceUnitId && a.Lane == effect.SourceLane).ToArray();
                if (sources.Length != 1) { issue = "引用攻击力的来源角色尚未确定"; return false; }
                var source = sources[0];
                if (!ClientFieldEffects.TryGetApplicableFields(battle, source, battle.Players.Contains(source),
                        BaseFields, out var sourceFields, out issue)) return false;
                sourceBase = ClientStatFormula.CalculateBaseAttack(source, divisor, BaseRate(sourceFields));
            }
            reference += ClientStatFormula.CalculateReferenceAttackAddition(sourceBase, effect.SkillEffectValue, divisor);
        }
        stats = new ClientAttackStats(attack, reference, missing, divisor, fields);
        return true;
    }

    internal int Attack(ActorSnapshot actor, IReadOnlyDictionary<int, string> names, int extra = 0) =>
        extra == 0 && actor.ObservedPanel is { } panel ? panel.Attack :
        ClientStatFormula.CalculateEffectiveAttack(actor, BaseAttack, divisor, names, chargeRate, reference, missingHp, extra);

    internal int Critical(ActorSnapshot actor, IReadOnlyDictionary<int, string> names, int extra = 0) =>
        noCritical ? 0 : (actor.ObservedPanel?.Critical ?? ClientStatFormula.CalculateCriticalRate(actor, names, criticalRate, false)) + extra;
}

namespace TSKDetail.Core;

public sealed partial class ClientActionPrediction
{
    // A branch owns only the combat state that can change within one UNISON.
    // Unit definitions, equipment, existing effects and field tables are read-only.
    internal sealed partial class Projection
    {
        internal BattleSnapshot Battle { get; }
        internal string? Limitation { get; private set; }
        internal List<string> Events { get; } = new();
        internal List<int> CriticalWindows { get; } = new();
        private TeamSnapshot Team => Battle.PlayerTeam;
        private TeamSnapshot Enemy => Battle.EnemyTeam;
        private int Divisor => Battle.Calculation.CorrectionDivisor;
        private readonly int targetLane;
        private readonly int[] order;
        private readonly bool highGauge;
        private readonly bool statusHit;
        internal bool StatusRoll { get; private set; }
        internal (long Low, long High) RemainingHp { get; private set; }
        internal (int Lane, int Slot)? BreakAt { get; set; }
        internal List<(int Lane, int Slot)>? ShieldBreaks { get; private set; }
        private List<(long Low, long High)>? durability;
        private Dictionary<int, (long Low, long High)>? personalHp;
        internal (long Low, long High)? ShieldLeft => Enemy.Barrier is { Type: 318 or 354 }
            ? (durability![0].Low, durability[^1].High) : null;
        internal bool GaugeMatters { get; private set; }
        internal int StunChoice { get; set; }
        internal int StunChoices { get; private set; } = 1;
        private ActorSnapshot Caster = null!;
        private ActorSnapshot Target => Battle.Enemies.First(a => a.Lane == targetLane);
        private int baseAttack;
        private int exAtCast;
        private int executionSlot;
        private bool stunnedWithSkill;
        private string? enemyExIssue;
        private bool HealDrive => Battle.Players.Any(p => p.ActiveEffects.Any(e => e.Type == 739));

        internal Projection(BattleSnapshot source, int[] lanes, int target, bool highGauge = false, bool statusHit = false)
        {
            order = lanes;
            targetLane = target;
            this.highGauge = highGauge;
            this.statusHit = statusHit;
            Battle = source.Fork();
            Battle.Scene = 9;
            Battle.AttackTeam = 0;
            Battle.Action = null;
            Battle.ManagedAttack = null;
            Battle.Command = new CommandSnapshot { ArrivalLanes = lanes, LeaderLane = lanes[0], TargetLane = target };
            Battle.PlayerTeam = source.PlayerTeam.Fork();
            Battle.EnemyTeam = source.EnemyTeam.Fork();
            Team.Barrier = source.PlayerTeam.Barrier?.Fork();
            Enemy.Barrier = source.EnemyTeam.Barrier?.Fork();
            Enemy.WeakGauge = source.EnemyTeam.WeakGauge?.Fork();
            RemainingHp = (Enemy.Hp, Enemy.Hp);
            if (source.BattleMode == 5)
                personalHp = source.Enemies.ToDictionary(t => t.Lane, t => (t.Hp, t.Hp));
            if (Enemy.Barrier is { Type: 318 or 354 } shield) durability = new() { (shield.Value, shield.Value) };
            Battle.Players = source.Players.Select(a => a.WithActiveEffects(a.ActiveEffects, a.AttributeState)).ToArray();
            Battle.Enemies = source.Enemies.Select(a => a.WithActiveEffects(a.ActiveEffects, a.AttributeState)).ToArray();
            Battle.Sisters = source.Sisters.Select(s => s.Fork()).ToArray();
        }

        internal Projection Fork() => new(Battle, order, targetLane, highGauge, statusHit)
        {
            RemainingHp = RemainingHp, durability = durability, BreakAt = BreakAt,
            personalHp = personalHp == null ? null : new(personalHp),
            StunChoice = StunChoice, StunChoices = StunChoices,
            ShieldBreaks = ShieldBreaks is null ? null : new(ShieldBreaks),
            StatusRoll = StatusRoll, Limitation = Limitation, GaugeMatters = GaugeMatters, enemyExIssue = enemyExIssue
        };

        private void Partial(string why) => Limitation ??= why;

        internal void Advance(int lane, int slot, int initialAttack, ClientDamagePrediction normal,
            ClientDamagePrediction incoming, ClientActionPrediction? prediction, RushPath path, int criticalRate, bool afterNormal = false,
            double expectedHealing = 0, double expectedReflection = 0, ClientDamagePrediction? weakAfterNormal = null)
        {
            Events.Clear();
            recoveryExSent = false;
            CriticalWindows.Clear();
            Caster = Battle.Players.First(p => p.Lane == lane);
            baseAttack = initialAttack;
            var selected = prediction?.Skill;
            int? cost = selected == null ? 0 : ClientSkillSelection.Cost(Battle, Caster, selected, path.AfterNormal);
            if (!afterNormal)
            {
                CriticalReaction(criticalRate, 0);
                bool blocked = Enemy.Barrier is not null || Enemy.WeakHpState?.DamageBlocked == true;
                var plain = normal.Reachable(criticalRate, Battle.Calculation.ProbabilityDivisor);
                if (personalHp != null)
                    ApplyPersonal(Target, plain);
                else if (!blocked && Target.ActiveEffects.Any(IsReaction))
                {
                    long Net(long packet) => ClientHitOutcome.TryResolveNormalHit(Battle, Caster, Target, packet, true,
                        out var result, out string reason) ? -result.TargetHpDelta : throw new InvalidOperationException(reason);
                    ReduceHp(new(Net(plain.Minimum), Net(plain.Maximum), plain.Mean - expectedHealing));
                    ApplyReflection(expectedReflection, ClientHitOutcome.ReflectionCount(Target.ActiveEffects));
                }
                else ReduceHp(plain);
                // Weak blocks the HP packet. The normal still spends stun and can fire Sister 36.
                if (Enemy.Barrier == null)
                {
                    var bonus = OutgoingStunBonus(Battle);
                    if (!bonus.HasValue) Partial("扣晕场地 1006 的条件未取得");
                    var stun = bonus.HasValue ? GetNormalStunRange(Caster, Target, Divisor, bonus.Value)
                        : (Minimum: 0, Maximum: 0);
                    if (stun.Minimum != stun.Maximum) Partial("普攻扣晕有分支");
                    Stun(Target, stun.Minimum);
                }
                else if (Enemy.Barrier is { } shield)
                {
                    if (shield.Type is 308 or 395 or 2016)
                    {
                        if (--shield.Value <= 0) Enemy.Barrier = null;
                    }
                    else if (shield.Type is 318 or 354)
                        SpendShield(0, new[] { (incoming, criticalRate) });
                }
                if (weakAfterNormal.HasValue && prediction?.WeakGauge == null)
                    AdvanceWeak(weakAfterNormal.Value.Reachable(criticalRate, Battle.Calculation.ProbabilityDivisor));
                CreditDefender(Target, 5, 1);
                Rush(path.AfterNormal);
                int before = Team.EffectiveEx;
                if (TryProjectExAtSkillStart(Battle, Caster, Divisor, out int after, out string issue))
                {
                    Team.Ex = after - 100 * (Team.SkillSubEx + Team.FieldSubEx);
                    Fire(27, before, after);
                }
                else Partial(issue);
                Gain(1);
            }
            if (selected == null) return;

            exAtCast = Team.EffectiveEx;
            if (cost is not int price) { Partial("技能费用不确定"); return; }
            price = ClientSkillSelection.Spend(selected, price, exAtCast);
            int balance = Team.Ex - price;
            int used = Math.Min(Team.SkillSubEx + Team.FieldSubEx, Math.Max(0, -balance / 100));
            int skillBars = Math.Min(used, Team.SkillSubEx);
            Team.SkillSubEx -= skillBars;
            Team.FieldSubEx -= used - skillBars;
            Team.Ex = Math.Max(0, balance);
            Fire(35, exAtCast, Team.EffectiveEx);
            int refund = ClientSkillSelection.ResonanceRefund(Team, Caster, price, Divisor);
            if (refund > 0)
            {
                int before = Team.EffectiveEx;
                Team.Ex = Math.Min(Team.MaxEx, Team.Ex + refund);
                Fire(27, before, Team.EffectiveEx);
                Events.Add($"共鸣返还 {Team.EffectiveEx - before} EX");
            }
            Fire(slot == 1 ? 13 : 14);
            int equipmentSlot = slot + (selected.Id > 0 ? 2 : 0);
            var effects = PrepareCast(selected, equipmentSlot);
            bool damageApplied = false;
            bool stunnedBefore = Enemy.IsStunned;
            foreach (var e in OrderedEffects(effects))
            {
                if (e.Type is >= 100 and < 200)
                {
                    if (e.Target == 1)
                    {
                        if (prediction!.SelfHpDamage is long debit) Team.Hp = Math.Max(0, Team.Hp - debit);
                        continue;
                    }
                    var cast = statusHit && prediction!.LandedPrediction != null ? prediction.LandedPrediction : prediction!;
                    if (!cast.SkillHasDamageEffect || damageApplied || cast.SkillDamageType != e.Type) continue;
                    // SkillTotal is already the sum across all hits and recipients.
                    damageApplied = true;
                    if (Enemy.Barrier is { } barrier && e.Type is not (105 or 106))
                    {
                        if (barrier.Type is 308 or 395 or 2016)
                        {
                            barrier.Value -= cast.SkillHitCount;
                            if (barrier.Value <= 0) Enemy.Barrier = null;
                        }
                        else if (cast.ShieldHits != null) SpendShield(slot, cast.ShieldHits);
                        else Partial($"屏障 {barrier.Type} 缺少受击包");
                    }
                    var damage = cast.DamageForStatus(statusHit);
                    foreach (var victim in Battle.Enemies.Where(t => cast.SkillTargets.ContainsKey(t.Lane)))
                        CreditDefender(victim, 8, cast.SkillHitCount);
                    int skillCrit = cast.SkillCriticalRate ?? criticalRate;
                    var impact = damage.Reachable(skillCrit, Battle.Calculation.ProbabilityDivisor);
                    if (!cast.StatusDependent && cast.ConditionalTotals.Count > 0)
                    {
                        var variants = cast.ConditionalTotals.Select(d => d.Reachable(skillCrit, Battle.Calculation.ProbabilityDivisor));
                        impact = new ClientDamageBranch(variants.Min(d => d.Minimum), variants.Max(d => d.Maximum), impact.Mean);
                    }
                    if (cast.WeakGauge is { } weak)
                        AdvanceWeak(weak.Remaining.Reachable(skillCrit, Battle.Calculation.ProbabilityDivisor));
                    if (personalHp != null)
                    {
                        foreach (var victim in Battle.Enemies.Where(t => cast.SkillTargets.ContainsKey(t.Lane)))
                            ApplyPersonal(victim, cast.SkillTargets[victim.Lane].Reachable(skillCrit, Battle.Calculation.ProbabilityDivisor));
                    }
                    else if (cast.SkillHitOutcome is { } reaction)
                    {
                        ReduceHp(reaction.TargetHpLoss.Reachable(skillCrit, Battle.Calculation.ProbabilityDivisor));
                        ApplyReflection(reaction.AttackerHpLoss.Expected, cast.ReflectionHits);
                    }
                    else
                    {
                        ReduceHp(impact);
                        if (cast.HitOutcomeIssue.Length != 0) Partial(cast.HitOutcomeIssue);
                    }
                    if (e.Type == 108 && e.Values.Length >= 4 && e.Values[3] > 0 && Team.Hp > Team.MaxHp)
                    {
                        long debit = (long)Math.Ceiling((Team.Hp - Team.MaxHp) * ClientDamageFormula.BattleRate(e.Values[3], Divisor));
                        Team.Hp -= debit;
                        Events.Add($"消耗过量 HP {debit:N0}");
                    }
                    if (Team.Rush < path.SkillStart) Rush(path.SkillStart);
                    // A critical grant precedes its own hit. Reaching a RUSH threshold
                    // on that hit can only change the next one.
                    for (int i = 0; i < path.Groups; i++)
                    {
                        if (cast.SkillCanCritical && cast.AttackAfterCriticalSister.HasValue)
                            CriticalReaction(skillCrit, i + 1);
                        if (i >= path.Blocked) Rush(Team.Rush + path.Step);
                    }
                    if (path.Blocked == path.Groups && path.Blocked > 0) continue;
                    if (OutgoingStunBonus(Battle) is not int bonus) Partial("扣晕场地 1006 的条件未取得");
                    else if (!BlocksStun(Caster, Target)) Stun(Target, SkillStunLoss(e, bonus, cast.SkillHitCount, cast.SkillTargets.Count));
                    stunnedWithSkill |= !stunnedBefore && Enemy.IsStunned;
                    continue;
                }
                if (IsTimedStatus(e) || e.Type == 405 && e.Apply == 1 && e.ApplyRate < Divisor)
                {
                    ApplyStatus(e, prediction!);
                    continue;
                }
                if (!Apply(e, Caster)) continue;
                if (ClientSisterTriggers.IsAttackRate(e.Type)) Fire(19);
                if (ClientSisterTriggers.IsEnemyDebuff(e)) Fire(25, after: e.Type);
            }
            if (selected.Effects.Count > effects.Length &&
                selected.Effects[effects.Length] is { Type: 356 or 359 } marker)
            {
                var armed = ClientDamageFormula.PrepareSkillEffect(marker, equipmentSlot, effects.Length + 1, Caster.ActiveEffects);
                Attach(Caster, armed, Caster, armed.Values[0]);
            }
            // The specified-skill reaction runs after the cast's direct effects.
            foreach (var effect in effects.Where(e => e.Type is 200 or 201))
                Fire(31, after: effect.Type);
            TriggerAllyCounters();
            Gain(2);
        }

        private SkillEffectDefinition[] PrepareCast(SkillSnapshot skill, int equipmentSlot)
        {
            executionSlot = equipmentSlot - 1;
            var effects = ClientSisterTriggers.EffectsBeforeCounter(skill)
                .Select((effect, i) => ClientDamageFormula.PrepareSkillEffect(effect, equipmentSlot, i + 1, Caster.ActiveEffects)).ToArray();
            // Target 100 reuses the first effect's recipients, before any movement.
            if (effects.Length > 0 && effects[0].Target is 1 or 2 or 4 or 21 or 23 or 24 or 25 or 27 or 30 or 34 or 49)
                foreach (var reused in effects.Skip(1).Where(e => e.Target == 100))
                {
                    reused.Target = effects[0].Target;
                    reused.TargetValues = effects[0].TargetValues;
                }
            return effects;
        }

        // Read a support's equipped values and eligible lanes without spending EX, dispatching
        // counters, or listing a Sister's independent grants as part of the skill.
        internal IEnumerable<(SkillEffectDefinition Effect, int? Value, int[]? Recipients)> SupportEffects(
            ActorSnapshot actor, int initialAttack, SkillSnapshot skill, int slot, bool beforeEx)
        {
            Caster = actor;
            baseAttack = initialAttack;
            exAtCast = Team.EffectiveEx;
            if (!beforeEx && TryProjectExAtSkillStart(Battle, actor, Divisor, out int after, out _))
                exAtCast = after;
            var effects = PrepareCast(skill, slot + (skill.Id > 0 ? 2 : 0));
            var enhancement = ClientSisterTriggers.ReadyAttackEnhancement(Battle, !beforeEx);
            foreach (var e in OrderedEffects(effects))
            {
                if (e.Type is 724 or 741 or 748 or 754) continue;
                var v = e.Values;
                int? value = e.Type switch
                {
                    601 or 605 or 607 or 608 or 610 or 612 or 613 or 614 when v.Length >= 4 => v[0] + v[2] * HealingCount(e),
                    602 when v.Length >= 3 && v[0] == 1 => v[2] * CountTeamAttributeOr(Battle.Players, v[1], _ => false),
                    602 when v.Length >= 3 && v[0] == 2 => v[2] * CountTeamRaceMask(Battle.Players, 1 << (v[1] - 1)),
                    611 when v.Length >= 3 => v[2] * CountTeamAttributeOr(Battle.Players, v[0],
                        a => ClientAttributeFormula.MatchesActorAttribute(a, v[1], false)),
                    702 or 712 when v.Length >= 3 => ExDrain(e),
                    _ => v.Length == 0 ? null : GrantValue(e)
                };
                int[]? lanes = null;
                if (e.Target is not (2 or 4 or 21 or 27 or 39 or 40 or 100) && e.Type is not (>= 600 and < 700))
                {
                    var matches = LivingAllies.Select(a => (a.Lane, Receives: Matches(a, e, beforeNormal: !beforeEx))).ToArray();
                    if (matches.All(m => m.Receives.HasValue))
                        lanes = matches.Where(m => m.Receives == true).Select(m => m.Lane + 1).ToArray();
                }
                if (enhancement != null && lanes is { Length: > 0 } && ClientSisterTriggers.IsAttackRate(e.Type))
                {
                    if (value is int amount)
                    {
                        var grant = ProjectEffect(e, actor, amount).EnhanceAttack(enhancement.Effects[0], Divisor);
                        value = grant.SkillEffectValue;
                        e.Time = grant.Time;
                    }
                    enhancement = null;
                }
                yield return (e, value, lanes);
            }
            if (effects.Length < skill.Effects.Count)
                yield return (skill.Effects[effects.Length], null, null);
        }

        private void TriggerAllyCounters()
        {
            foreach (var owner in Battle.Players)
            {
                if (owner.Lane == Caster.Lane || owner.IsDead || owner.IsDefeated ||
                    !owner.ActiveEffects.Any(e => e.Type == 30022 && !e.Suppressed && !e.IsProhibited)) continue;
                string issue = "";
                var counters = ClientHitOutcome.ProjectHitCounters(Battle, owner, true, null, null,
                    ref issue, projectMovement: false);
                if (issue.Length > 0) Partial(issue);
                foreach (var counter in counters)
                {
                    foreach (var (lane, buff) in counter.AttackBuffs)
                    {
                        var ally = Battle.Players.First(a => a.Lane == lane);
                        ally.ActiveEffects = ally.ActiveEffects.Append(buff).ToArray();
                    }
                    if (counter.AttackBuffs.Count > 0)
                        Events.Add($"{owner.Unit.CharacterName} 反击增攻 · {counter.AttackBuffs.Count} 人");
                    var entries = owner.ActiveEffects.ToList();
                    int i = entries.FindIndex(e => e.Type == counter.MarkerType);
                    if (counter.UsesAfter == 0) entries.RemoveAt(i);
                    else entries[i] = entries[i].WithRemainingUses(counter.UsesAfter);
                    owner.ActiveEffects = entries;
                }
            }
        }

        private void CreditDefender(ActorSnapshot target, int eventId, int count)
        {
            if (TryCreditEnemyEx(Battle, target, Divisor, eventId, count, 0, out int balance, out string issue))
                Enemy.Ex = balance;
            else enemyExIssue = issue;
        }

        internal void ContinueSkill(int lane, int baseAtk, RushPath path, int completed)
        {
            Caster = Battle.Players.First(p => p.Lane == lane);
            baseAttack = baseAtk;
            // All grants from completed packets are already present in this snapshot.
            for (int hit = Math.Max(path.Blocked, completed); hit < path.Groups; hit++) Rush(Team.Rush + path.Step);
            Gain(2);
            if (Battle.BattleMode is not (6 or 7)) Partial("余段结算后同步血量与眩晕");
        }

        private void AdvanceWeak(ClientDamageBranch remaining)
        {
            var gauge = Enemy.WeakGauge!;
            if (!gauge.IsWarning) return;
            gauge.Value = (long)Math.Round(remaining.Mean);
            if (remaining.Minimum != remaining.Maximum)
                Events.Add($"Weak 余量 {remaining.Minimum:N0}–{remaining.Maximum:N0}");
            if (remaining.Minimum > 0) return;
            if (remaining.Maximum > 0)
            {
                Partial("Weak 击破取决于伤害浮动");
                Enemy.WeakHpState = null;
                return;
            }
            var post = ProjectWeakBreak(Battle, gauge, out string issue);
            gauge.IsWarning = false;
            gauge.IsBroken = true;
            Events.Add("Weak 击破");
            if (issue.Length != 0)
            {
                Enemy.WeakHpState = null;
                Partial(issue);
                return;
            }
            Enemy.WeakHpState = new WeakHpSnapshot { MinimumHp = gauge.MinimumHpAfterBreak!.Value };
            if (post == null) return;
            var stunned = post.Enemies.Where((n, i) => n.StunWt > Battle.Enemies[i].StunWt).ToArray();
            Battle.Enemies = post.Enemies;
            if (!ReferenceEquals(Battle.Players, post.Players))
            {
                Battle.Players = post.Players;
                Caster = Battle.Players.First(p => p.Lane == Caster.Lane);
            }
            if (stunned.Length == 0) return;
            stunnedWithSkill = true;
            Events.Add("Weak 击破强制眩晕");
            Fire(11);
            foreach (var note in stunned) note.IsStunned = false;
        }

        private void ApplyPersonal(ActorSnapshot enemy, ClientDamageBranch damage)
        {
            var previous = personalHp![enemy.Lane];
            var low = previous.Low - damage.Maximum;
            var high = previous.High - damage.Minimum;
            personalHp[enemy.Lane] = (low, high);
            enemy.Hp -= (long)Math.Round(damage.Mean);
            if (previous.High <= 0 || low > 0) return;
            if (high > 0)
            {
                Partial($"敌方 {enemy.Lane + 1} 号位的击破取决于伤害浮动");
                return;
            }
            enemy.IsDefeated = true;
            Enemy.RemainingDefeats--;
            Events.Add($"敌方 {enemy.Lane + 1} 号位击破");
        }

        private void ApplyReflection(double average, int hits)
        {
            if (hits > 0 && Team.Barrier is { Type: 308 or 395 or 2016 } shield)
            {
                long spent = Math.Min(shield.Value, hits);
                var owner = Battle.Players.FirstOrDefault(a => a.Unit.Id == shield.SourceUnitId && a.Lane == shield.SourceLane);
                if (ClientHitOutcome.TryReadCountBarrierResponse(shield, owner, out var response, out var reason))
                {
                    if (owner != null && response.Move is int move)
                        owner.RemainingNotes = ClientHitOutcome.MoveCountBarrierSource(owner.RemainingNotes, move, spent);
                    if (owner != null && response.ExGain > 0)
                    {
                        int previous = Team.EffectiveEx;
                        Team.Ex = Math.Min(Team.MaxEx, Team.Ex + (int)spent * ApplyExSendReduction(owner, response.ExGain, Divisor));
                        Fire(27, previous, Team.EffectiveEx);
                    }
                }
                else Partial(reason);
                shield.Value -= spent;
                if (shield.Value == 0) Team.Barrier = null;
            }
            if (average <= 0) return;
            Team.Hp = Math.Max(0, Team.Hp - (long)Math.Round(average));
            Events.Add($"反伤约 {average:N0}");
        }

        private void ReduceHp(ClientDamageBranch hit)
        {
            if (Battle.BattleMode is 6 or 7) return;
            long floor = Enemy.WeakHpState?.MinimumHp ?? 0;
            // Track reachable shared HP separately from the raw packets: an already committed
            // action can still submit overkill damage after HP has reached zero.
            RemainingHp = (Math.Max(floor, RemainingHp.Low - hit.Maximum),
                           Math.Max(floor, RemainingHp.High - hit.Minimum));
            Enemy.Hp = Math.Max(floor, Enemy.Hp - (long)Math.Round(hit.Mean));
        }

        private void SpendShield(int slot, IReadOnlyList<(ClientDamagePrediction Hit, int Critical)> hits)
        {
            // Gaps between crit and non-crit bands matter: a small following hit must not
            // be offered as a shield break if no surviving durability fits that hit.
            bool canBreak = false;
            foreach (var (hit, critical) in hits)
            {
                var next = new List<(long Low, long High)>();
                foreach (var band in durability!)
                {
                    void Spend(ClientDamageBranch amount)
                    {
                        long low = band.Low - amount.Maximum, high = band.High - amount.Minimum;
                        if (low <= 0) canBreak = true;
                        if (high > 0) next.Add((Math.Max(1, low), high));
                    }
                    if (critical < Battle.Calculation.ProbabilityDivisor) Spend(hit.NonCritical);
                    if (critical > 0) Spend(hit.Critical);
                }
                durability = new();
                foreach (var band in next.OrderBy(b => b.Low))
                {
                    if (durability.Count == 0 || band.Low > durability[^1].High + 1) durability.Add(band);
                    else durability[^1] = (durability[^1].Low, Math.Max(durability[^1].High, band.High));
                }
                if (durability.Count == 0) break;
            }
            var step = (Caster.Lane, slot);
            if (canBreak && durability!.Count != 0) (ShieldBreaks ??= new()).Add(step);
            if (durability!.Count == 0 || canBreak && BreakAt == step)
            {
                Enemy.Barrier = null;
                Events.Add(slot == 0 ? "普攻破盾" : $"EX{slot} 破盾");
                return;
            }
            var (min, max) = ShieldLeft!.Value;
            Enemy.Barrier!.Value = max;
            Events.Add(min == max ? $"盾余 {max:N0}" : $"盾余 {min:N0}–{max:N0}");
        }

        private void Stun(ActorSnapshot enemy, int decrease)
        {
            if (Enemy.Stun <= 0 || decrease <= 0) return;
            int before = Enemy.Stun;
            Enemy.Stun = Math.Max(0, Enemy.Stun - decrease);
            foreach (var unit in Battle.Enemies)
            {
                if (ReflectionAtStun(unit, before, Enemy.Stun, Divisor) is { } reflection)
                    unit.ActiveEffects = unit.ActiveEffects.Append(reflection).ToArray();
                if (unit.EnemyAbilities != null)
                    foreach (var ability in unit.EnemyAbilities)
                        if (!ability.IsExecuting && ability.Effect is
                            { Trigger: 6, Type: 345, Target: 1, TriggerValues.Length: > 0 } immunity &&
                            before > immunity.TriggerValues[0] && Enemy.Stun <= immunity.TriggerValues[0])
                        {
                            if (immunity.TriggerRate < Divisor || immunity.Apply == 1 && immunity.ApplyRate < Divisor)
                                Partial("达到眩晕槽阈值后的击退免疫存在概率分支");
                            else
                                unit.ActiveEffects = unit.ActiveEffects.Append(immunity).ToArray();
                        }
                if (CleansesAtStun(unit, before, Enemy.Stun, Divisor) && unit.ActiveEffects.Any(CanCleanse))
                {
                    unit.ActiveEffects = unit.ActiveEffects.Where(e => !CanCleanse(e)).ToArray();
                    Events.Add($"敌方 {unit.Lane + 1} 号位解除减益");
                }
            }
            if (Enemy.Stun != 0) return;
            if (ProjectNormalStunWt(enemy, Battle) is not int wt)
            {
                Partial("眩晕恢复 CT 未取得");
                return;
            }
            Fire(36);
            enemy.StunWt = wt;
            // The per-Note flag is an event and is cleared after dispatch. StunWt
            // and the team stun state continue through subsequent members.
            enemy.NormalStunCount++;
            enemy.StunCount++;
            Enemy.IsStunned = true;
            Events.Add($"敌方 {enemy.Lane + 1} 号位眩晕");
            Fire(11);
            enemy.IsStunned = false;
        }

        private void CriticalReaction(int rate, int hit)
        {
            if (rate <= 0) return;
            var ready = Battle.Sisters.FirstOrDefault(s => s.MaxGauge > 0 && s.Gauge >= s.MaxGauge &&
                s.Unit.SisterActiveSkills.Any(k => k.Trigger?.Type == 17));
            if (ready == null) return;
            if (rate >= Battle.Calculation.ProbabilityDivisor)
            {
                Fire(17);
                return;
            }
            if (Battle.SimulatedFirstCritical is not int chosen)
            {
                Partial("首次暴击会改变后续增益 · 可切换技能预演");
                return;
            }
            CriticalWindows.Add(hit);
            if (chosen == hit)
            {
                Events.Add(hit == 0 ? "普攻暴击" : $"EX 第 {hit} 段首次暴击");
                Fire(17);
            }
        }

        private void Gain(int kind)
        {
            foreach (var sister in Battle.Sisters)
            {
                int low = 0, high = 0;
                if (sister.GaugeIncreaseRules is { } rules)
                {
                    foreach (var rule in rules.Where(r => r.Event == kind))
                    {
                        low += rule.Minimum;
                        high += Math.Max(rule.Minimum, rule.MaximumExclusive - 1);
                    }
                }
                else if (kind == 1 && sister.NormalAttackGaugeGainMinimum is int min &&
                         sister.NormalAttackGaugeGainMaximum is int max)
                {
                    low = min;
                    high = max;
                }
                sister.Gauge += highGauge ? high : low;
                sister.GaugeSpread += high - low;
            }
        }

        private void Rush(int after)
        {
            int before = Team.Rush;
            for (int value = before + 1; value <= after; value++)
            {
                Team.Rush = value;
                Fire(12, value - 1, value);
                foreach (var ally in Battle.Players)
                {
                    if (ally.MajestyCount.HasValue) ally.MajestyCount++;
                    if (ally.Craving is { Enabled: true, RushInterval: > 0 } level)
                        ally.Craving = new CravingSnapshot
                        {
                            Enabled = true, Maximum = level.Maximum, RushInterval = level.RushInterval,
                            Level = ProjectCravingLevel(level, 1)!.Value,
                            RushAccumulated = (level.RushAccumulated + 1) % level.RushInterval
                        };
                }
            }
            if (before == after) return;
            int ex = Team.EffectiveEx;
            if (!TryRushEnergy(Battle, after, true, out int gained, out string issue)) Partial(issue);
            else if (gained != 0)
            {
                Team.Ex = Math.Min(Team.MaxEx, Team.Ex + gained);
                if (Team.EffectiveEx > ex)
                {
                    Events.Add($"R{after} 回能 +{Team.EffectiveEx - ex}");
                    Fire(27, ex, Team.EffectiveEx);
                }
            }
            foreach (var enemy in Battle.Enemies)
                foreach (var ability in enemy.Unit.EnemySkills)
                    if (ReadEnemyRushReduction(ability, Divisor) is { } cut && after % cut.Interval == 0)
                        Attach(enemy, ability.Effects[0], enemy, cut.Amount);
        }

        private IEnumerable<SkillEffectDefinition> OrderedEffects(IReadOnlyList<SkillEffectDefinition> effects)
        {
            // Read an override at its destination. Earlier registrations (e.g. super
            // charge) must be visible before a subsequent grant checks its conditions.
            for (int index = 0; index < effects.Count; index++)
            {
                var effect = effects[index];
                if (effect.Type is 703 or 707 or 709) continue;
                if (effect.Type is not (>= 100 and < 200))
                {
                    for (int j = 0; j < effects.Count; j++)
                    {
                        var change = effects[j];
                        if (change.Type is not (703 or 707 or 709) || change.Values.ElementAtOrDefault(3) != index + 1) continue;
                        ActorSnapshot? neighbor = null;
                        if (change.Apply == 10 && effect.Target is 30 or 34)
                        {
                            int lane = Caster.Lane + (effect.Target == 30 ? -1 : 1);
                            neighbor = LivingAllies.FirstOrDefault(p => p.Lane == lane);
                            if (neighbor == null) continue;
                        }
                        bool? applies = Condition(change, neighbor);
                        if (applies == true)
                            Array.Copy(change.Values, effect.Values, Math.Min(3, effect.Values.Length));
                        else if (applies == null && effect.Type != 705) Partial($"覆盖条件 {change.Apply}");
                    }
                }
                yield return effect;
            }
        }

        private void Fire(int kind, int before = 0, int after = 0)
        {
            Dispatch(kind, before, after);
            // A debuff and an ailment each have their own event, followed by 26.
            if (kind is 25 or 16) Dispatch(26, before, after);
        }

        private void Dispatch(int kind, int before, int after)
        {
            foreach (var sister in Battle.Sisters)
            {
                int low = highGauge ? sister.Gauge - sister.GaugeSpread : sister.Gauge;
                if (sister.MaxGauge <= 0 || low + sister.GaugeSpread < sister.MaxGauge) continue;
                foreach (var skill in sister.Unit.SisterActiveSkills)
                {
                    if (skill.Trigger is not { } t) continue;
                    int v = t.Values.ElementAtOrDefault(0);
                    bool match = t.Type switch
                    {
                        12 => kind == 12 && v > 0 && after % v == 0,
                        27 => kind == 27 && before < v && after >= v,
                        31 => kind == 31 && t.Values.Contains(after),
                        35 => kind == 35 && before > v && after <= v,
                        15 => kind is 13 or 14,
                        28 => kind is 13 or 14 && ClientSisterTriggers.MatchesExDesignation(Caster, kind - 12, t) == true,
                        33 => kind is 13 or 14 && (ClientAttributeFormula.MatchesActorAttribute(Caster, v, false) == true ||
                            Caster.Unit.AttackKind == t.Values.ElementAtOrDefault(1)),
                        25 => kind == 25 && (v == 0 || v == after),
                        16 => kind == 16 && (v == 0 || v == after),
                        _ => t.Type == kind
                    };
                    if (!match) continue;
                    if (low < sister.MaxGauge) GaugeMatters = true;
                    if (sister.Gauge < sister.MaxGauge) continue;
                    if (t.Type is not (11 or 17) && t.Rate != Divisor) { Partial($"支援 {sister.Unit.CharacterName} 发动概率"); return; }
                    sister.Gauge = sister.GaugeSpread = 0;
                    sister.SkillUses++;
                    string at = kind == 12 ? $"R{after} " : "";
                    Events.Add($"{at}{ClientSisterTriggers.SisterName(sister)} 发动");
                    var effects = skill.Effects;
                    if (ClientSisterTriggers.IsAttackEnhancement(skill))
                    {
                        // The first registered effect is present now, later grants on the
                        // same skill have not happened yet. Do not modify the live snapshot.
                        var boost = effects[0];
                        foreach (var ally in LivingAllies)
                        {
                            if (ally.ActiveEffects.Any(e => !e.CanEnhanceAttack().HasValue))
                                Partial("增攻缺少第 4 个参数，无法判定支援强化");
                            ally.ActiveEffects = ally.ActiveEffects.Select(e => e.EnhanceAttack(boost, Divisor)).ToArray();
                        }
                        Events.Add($"增攻 +{100d * boost.Values[0] / Divisor:0.##} 个百分点 · 剩余 CT +{100d * boost.Values[1] / Divisor:0.##}%");
                        return;
                    }
                    if (effects.Any(e => e.Type is 703 or 707 or 709))
                    {
                        effects = effects.Select((e, i) => ClientDamageFormula.PrepareSkillEffect(
                            e, 0, i + 1, Array.Empty<EffectSnapshot>())).ToArray();
                    }
                    foreach (var effect in OrderedEffects(effects))
                        Apply(effect, Caster, sister);
                    return; // the client stops at the first eligible Sister for a single event
                }
            }
        }

        private bool? Condition(SkillEffectDefinition effect, ActorSnapshot? recipient = null, bool rolling = false)
        {
            var args = effect.ApplyValues;
            int value = args.ElementAtOrDefault(0);
            var subject = recipient ?? (effect.Target is 2 or 4 or 21 or 27 ? Target : Caster);
            if (!rolling && effect.Apply != 0 && effect.ApplyRate < Divisor) return null;
            return effect.Apply switch
            {
                0 => true,
                1 when rolling || effect.Type == 414 => true,
                15 => HasBadStatus(subject.ActiveEffects),
                34 => MatchesAttributeMask(subject, value),
                28 when args.Length >= 3 && args[2] == 0 => HasTeamAttributeCount(Battle.Players, value, args[1]),
                10 => ClientAttributeFormula.MatchesActorAttribute(subject, value, false),
                13 => subject.StunWt > 0,
                14 => subject.StunWt == 0,
                16 => MatchesRace(subject, value),
                21 => MatchesAffiliation(subject, value),
                23 => HealDrive || Team.Hp > Team.MaxHp,
                24 => HealDrive || Team.Hp >= Team.MaxHp + Team.MaxHp * Team.OverHealRate / Divisor,
                27 => (Caster.NoteStatus & 6) != 0,
                29 => subject.Unit.Role == value,
                31 => order.Length > 1 && order.Length >= value,
                32 => subject.ActiveEffects.Any(e => e.Type > 0 && args.Contains(e.Type)),
                35 => Caster.ActiveEffects.Any(e => args.Contains(e.Type)),
                36 => !Caster.ActiveEffects.Any(e => args.Contains(e.Type)),
                39 when args.Length >= 2 => MatchesAttributeOrRaceMask(subject, value, args[1]),
                38 when args.Length >= 2 && value == 2 => IsFarthestMatch(0, 1 << (args[1] - 1)),
                42 when args.Length >= 3 => (args[2] == 1 ? Battle.Enemies : Battle.Players)
                    .Count(a => a.ActiveEffects.Any(e => e.Type == value)) >= args[1],
                43 when args.Length >= 2 => HasTeamAffiliationCount(Battle.Players, value, args[1]),
                44 => DistinctTeamAttributeCount(Battle.Players, Caster, Caster.ActiveEffects) >= value,
                45 when args.Length >= 3 => HasMatchingNotes(Battle.Players, args[2], p =>
                    (value == 0 ? false : MatchesRace(p, value)) |
                    (args[1] == 0 ? false : ClientAttributeFormula.MatchesActorAttribute(p, args[1], false))),
                97 when Caster.Craving != null => Caster.Craving.Level >= value,
                47 when args.Length >= 2 => ClientSkillSelection.TryGetUseCountAtExecution(Caster.SkillUseCounts,
                    value, executionSlot, out int uses) ? uses >= args[1] : null,
                48 => Team.Rush >= value,
                63 => Battle.Players.Select(p => p.Unit.Attribute).Distinct().Count() >= value,
                50 => stunnedWithSkill,
                52 when args.Length >= 3 => CountDistinctRoles(Battle.Players,
                    p => MatchesAttributeOrRaceMask(p, value, args[1])) is int kinds ? kinds >= args[2] : null,
                53 when args.Length >= 3 => order.Length > 1 & HasMatchingNotes(
                    Battle.Players.Where(p => order.Contains(p.Lane)), args[2], p => MatchesAttributeOrRaceMask(p, value, args[1])),
                54 when args.Length >= 2 => IsFarthestMatch(value, args[1]),
                56 => order.Length == value,
                57 => subject.Unit.Attribute == value,
                64 => exAtCast >= value,
                65 => exAtCast <= value,
                66 when args.Length >= 2 => HasTeamAttackKindCounts(Battle.Players, value, args[1]),
                69 => ClientSisterTriggers.StunnedCount(Battle) >= value,
                73 => HealDrive,
                74 => Caster.MochiCount >= value,
                75 or 76 when args.Length >= 2 && value == 1 && args[1] == 3 =>
                    LeftPairMatches(Battle.Players, Caster.Lane, effect.Apply == 75),
                82 when args.Length >= 3 => HasMatchingNotes(Battle.Players, args[2], p =>
                    ClientAttributeFormula.MatchesActorAttribute(p, value, false) | MatchesAffiliation(p, args[1])),
                79 when args.Length >= 2 => (args.ElementAtOrDefault(2) == 1 ? Battle.Enemies : Battle.Players)
                    .Count(a => a.ActiveEffects.Any(e => e.Type == value)) <= args[1],
                89 => ClientFlameWorldFormula.GetInsideCount(Enemy) is int count ? count >= value : null,
                90 => Battle.Enemies.Sum(e => e.NormalStunCount) >= value,
                95 => Caster.ActiveEffects.Count(a => a.Type is >= 400 and < 600) >= value,
                94 => order.Length > 1 && Battle.Players.Where(a => order.Contains(a.Lane))
                    .Select(a => a.Unit.Attribute).Distinct().Count() >= value,
                96 => Caster.Delusion is { } state ? state.Level >= value : null,
                _ => null
            };
        }

        // Target 23/24 ranks distinct timeline positions. Allies at the same CT form a single group.
        // Movement happens outside this committed ACT, so target 100 keeps its original recipients.
        private IEnumerable<ActorSnapshot> LivingAllies => Battle.Players.Where(p => !p.IsDead && !p.IsDefeated);

        private bool? IsFarthestMatch(int attributeMask, int raceMask)
        {
            int rear = LivingAllies.Max(p => p.RemainingNotes);
            return HasMatchingNotes(LivingAllies.Where(p => p.RemainingNotes == rear), 1,
                p => MatchesAttributeOrRaceMask(p, attributeMask, raceMask));
        }

        private bool? Matches(ActorSnapshot recipient, SkillEffectDefinition effect, bool beforeNormal = false)
        {
            int delta = recipient.Lane - Caster.Lane;
            bool? direct = effect.Target switch
            {
                1 => delta == 0,
                23 or 24 => LivingAllies.Where(p => p.RemainingNotes < recipient.RemainingNotes)
                    .Select(p => p.RemainingNotes).Distinct().Count() == effect.Target - 22,
                25 => recipient.RemainingNotes == LivingAllies.Max(p => p.RemainingNotes),
                26 => recipient.StunWt > 0,
                30 => delta == -1,
                31 => MatchesLeftPairTarget(Caster, recipient, effect),
                34 => delta == 1,
                35 => delta == 1 || delta == 2,
                36 => delta is 1 or 3,
                44 => delta != 0,
                49 => Math.Abs(delta) == effect.TargetValues.ElementAtOrDefault(0),
                51 when effect.TargetValues.Length >= 2 && recipient.Unit.Role > 0 =>
                    MatchesAttributeMask(recipient, effect.TargetValues[0]) &
                    ((effect.TargetValues[1] & (1 << (recipient.Unit.Role - 1))) != 0),
                62 => (recipient.NoteStatus & 6) != 0,
                63 or 300 => order.Length > 1 && order.Contains(recipient.Lane),
                305 => delta == 0,
                68 => ClientAttributeFormula.MatchesActorAttribute(recipient, Caster.Unit.Attribute, false)
                    | (Caster.AttributeState?.AdditionalAttribute is > 0 and int extra
                        ? ClientAttributeFormula.MatchesActorAttribute(recipient, extra, false) : false),
                _ => null
            };
            bool? target = direct ?? AllyTarget(Battle.Players, recipient, recipient.ActiveEffects, effect);
            if (target != true) return target;
            if (effect.Apply == 0 && effect.ApplyRate >= Divisor) return true;
            if (effect.Apply == 19 && effect.ApplyRate >= Divisor)
            {
                // The skill checks the remaining stun gauge after the normal. Support
                // details also run on the command frame, before that debit has happened.
                int threshold = effect.ApplyValues[0];
                if (!beforeNormal || Enemy.Barrier != null || Enemy.WeakHpState?.DamageBlocked == true)
                    return Enemy.Stun >= threshold;
                if (OutgoingStunBonus(Battle) is not int bonus) return null;
                var (min, max) = GetNormalStunRange(Caster, Target, Divisor, bonus);
                if (Enemy.Stun - min < threshold) return false;
                return Enemy.Stun - max >= threshold ? true : null;
            }
            return effect.Apply switch
            {
                23 or 24 or 27 or 28 or 29 or 31 or 32 or 35 or 36 or 38 or 39 or 42 or 43 or 44 or 45 or 47 or 48 or 50 or 52 or 53 or 54 or 56 or 57 or 63 or 64 or 65 or 69 or 73 or 74 or 75 or 76 or 79 or 82 or 89 or 90 or 94 or 95 or 97 =>
                    Condition(effect, recipient),
                _ => AllyApplication(Battle.Players, recipient, recipient.ActiveEffects, effect, Divisor, Caster.NoteStatus)
            };
        }

        private int? GrantValue(SkillEffectDefinition effect)
        {
            var v = effect.Values;
            var party = Battle.Players;
            switch (effect.Type)
            {
                case 30023 or 441 when v.Length >= 3:
                    var matches = party.Select(p => MatchesRace(p, v[1]) | MatchesAffiliation(p, v[2])).ToArray();
                    return matches.Any(m => !m.HasValue) ? null : v[0] * matches.Count(m => m == true);
                case 370 when v.Length >= 3 && v[1] == 2:
                    return v[0] * CountTeamRaceMask(party, 1 << (v[2] - 1));
                case 349 or 30060 when v.Length >= 2 && Team.MaxHp > 0:
                    return v[0] + v[1] * (int)(100 * Math.Max(0, Team.Hp - Team.MaxHp) / Team.MaxHp);
                case 374 when v.Length >= 3 && v[1] == 1:
                    return v[0] * CountTeamAttributeOr(party, v[2], _ => false);
                case 371 or 372 or 394 or 374 when v.Length >= 3:
                    int aff = effect.Type == 374 ? v[2] : v[1];
                    if (party.Any(p => !MatchesAffiliation(p, aff).HasValue)) return null;
                    return v[0] * party.Count(p => MatchesAffiliation(p, aff) == true);
                case 30034 when v.Length >= 2:
                    return v[0] + v[1] * party.Select(p => p.Unit.Role).Distinct().Count();
                case 30035 when v.Length >= 2:
                    return v[0] + v[1] * Team.Stun;
                case 30036 when v.Length >= 2:
                    return ClientSisterTriggers.StunAttackRate(Battle, effect);
                case 30055 when v.Length >= 5 && v[4] == 1 && Team.MaxStun > 0:
                    return Math.Clamp(v[0] + v[1] * (Team.MaxStun - Team.Stun), 0, v[2]);
                case 30059 when v.Length >= 5 && (v[4] == 1 || v[1] == 0):
                    return Math.Clamp(v[0] + v[1] * Team.Rush, 0, v[2]);
                case 367 when effect.Target == 1 && v.Length >= 2:
                    return ResolveSubAttribute(party, Caster, v);
                case 432 when v.Length >= 3 && Caster.Awakening is { } transform:
                    return Math.Min(v[0] + transform.Uses * v[1], v[2]);
                case 381 or 382 when v.Length >= 3:
                    return ClientSkillSelection.TryGetPreviousOrMaskedUseCount(Caster.SkillUseCounts, 0, executionSlot, out int prior)
                        ? Math.Min(v[0] + Math.Max(0, prior) * v[1], v[2]) : null;
                case 428 when v.Length >= 5:
                    return ClientSkillSelection.TryGetPreviousOrMaskedUseCount(Caster.SkillUseCounts, v[4], executionSlot, out int count)
                        ? Math.Min(v[0] + v[1] * Math.Max(0, count), v[2]) : null;
                case 30037 when v.Length >= 3:
                    return v[0] + v[2] * party.Count(p => p.Unit.AttackKind == v[1]);
                case 30027 when v.Length >= 3:
                    return v[0] + v[2] * party.Count(p => p.Unit.Role == v[1]);
                case 30053 when v.Length >= 3 && v[1] == 1:
                    return v[0] * party.Count(p => MatchesAttributeMask(p, v[2]) == true);
                case 30062 or 30064 or 30065:
                    return ClientSkillSelection.FixedGrant(effect, party, baseAttack);
                case 350 or 351 when v.Length >= 3:
                    return v[0] * CountTeamAttributeOr(party, v[2], _ => false);
                case 30050:
                    return v[0] * ClientFlameWorldFormula.GetInsideCount(Enemy);
                case 30028 when v.Length >= 3:
                    return v[0] * party.Count(p => p.Unit.Role == v[2]);
                case 30044 when v.Length >= 3:
                    return ClientSkillSelection.TryGetPreviousOrMaskedUseCount(Caster.SkillUseCounts, v[1], executionSlot, out int uses)
                        ? Math.Min(v[0] * Math.Max(0, uses), v[2]) : null;
                case 30038 when v.Length >= 3:
                    if (party.Any(p => p.Unit.Affiliations == null && p.Unit.AttackKind != v[1])) return null;
                    return v[0] * party.Count(p => p.Unit.AttackKind == v[1] || p.Unit.Affiliations!.Contains(v[2]));
                case 30009 when v.Length >= 2:
                    return v[0] * CountTeamRaceMask(party, v[1]);
                case 365 or 30041 or 30042 when v.Length >= 3:
                    return v[0] * CountTeamAttributeOr(party, v[1], p => p.Unit.AttackKind == v[2]);
                case 352 or 353 when v.Length >= 3:
                    return v[0] * CountTeamRaceMask(party, 1 << (v[2] - 1));
                case 373 or 385 or 422:
                    return order.Length > 1 ? v[0] * order.Length : 0;
                case 325 or 326 or 30010 or 30019:
                    return v[0] * DistinctTeamAttributeCount(party, Caster, Caster.ActiveEffects);
                case 30011:
                    return 0;
                case 30013:
                    return v[0] + Battle.Enemies.Count(n => n.StunWt > 0) * v[1];
                case 360 or 399 or 415:
                    return Math.Min(v[0] + Team.Rush * v[1], v[2]);
                case 380 when v.Length >= 5 && v[1] > 0:
                    return Math.Min(v[4] + baseAttack / v[1] * v[0], v[2]);
                case 391 when v.Length >= 5 && v[1] > 0 && Caster.MaxHp > 0:
                    return (int)Math.Min(v[4] + Caster.MaxHp / v[1] * v[0], v[2]);
                case 366 or 389 when v.Length >= 2:
                    return v[0] * Battle.Enemies.Count(n => n.ActiveEffects.Any(a => a.Type == v[1]));
                case 30017 when v.Length >= 3 && Caster.Awakening is { } state:
                    return AwakeningCriticalBonus(v, state.Uses);
                case 362 or 364 or 420 or 30000:
                    return v[0] * CountTeamAttributeOr(party, v[1], ally => MatchesRace(ally, v[2]));
                case 324 or 363 or 393 or 421:
                    return v[0] * CountTeamAttributeOr(party, v[1], ally => MatchesAffiliation(ally, v[2]));
                case 320 or 321:
                    return v[0] * CountTeamAttributeOr(party, v[1], _ => false);
                case 340 or 341:
                    return v[0] * CountTeamRaceMask(party, 1 << (v[1] - 1));
                case 410:
                    return TeamVulnerability(party, v);
                case 426 or 30007:
                    return v[0] * (v[1] switch
                    {
                        1 => party.Count(a => MatchesAttributeMask(a, v[2]) == true),
                        2 => CountTeamRaceMask(party, v[2]),
                        3 => party.Count(a => (v[2] & (1 << (a.Unit.AttackKind - 1))) != 0),
                        _ => null
                    });
                case 419 or 30048 or 30049:
                    return v[0] * party.Select(a => a.Unit.Attribute).Distinct().Count();
                case 30040:
                    return 0;
                case 300 or 301 or 302 or 303 or 304 or 307 or 30058 or 30061 or 739 or 310 or 330 or 331 or 337 or 338 or 339 or 357 or 367 or 375
                    or 309 or 316 or 319 or 345 or 355 or 358 or 376 or 383 or 400 or 401 or 402 or 403 or 404 or 413 or 414 or 416 or 443 or 417 or 425 or 427
                    or 429 or 430 or 434 or 435 or 436 or 30005 or 30014 or 30022:
                    return v[0];
                default: return null;
            }
        }

        private int EnemyOrder(int lane)
        {
            if (Battle.SkillEnemyLaneOrder is { } order)
            {
                for (int i = 0; i < order.Count; i++)
                    if (order[i] == lane) return i;
                return order.Count;
            }
            return Battle.FirstSkillEnemyLane == lane ? 0 : 1;
        }

        // Random Note selection precedes the 405 immunity and existing-stun checks.
        // Enumerate subsets, not permutations: only the chosen lanes cross into the next hit.
        private bool RandomStun(int count, int duration)
        {
            var enemies = Battle.Enemies.Where(e => !e.IsDead && !e.IsDefeated).ToArray();
            if (enemies.Length <= count) return ForceStun(enemies, duration);
            var masks = Enumerable.Range(1, (1 << enemies.Length) - 1)
                .Where(mask => enemies.Select((_, i) => (mask >> i) & 1).Sum() == count).ToArray();
            int chosen = masks[StunChoice / StunChoices % masks.Length];
            StunChoices *= masks.Length;
            var recipients = enemies.Where((_, i) => (chosen & (1 << i)) != 0).ToArray();
            Events.Add($"随机强晕预演 · 选中敌方 {string.Join("、", recipients.Select(a => a.Lane + 1))} 列");
            return ForceStun(recipients, duration);
        }

        private bool ForceStun(IEnumerable<ActorSnapshot> victims, int duration)
        {
            if (Enemy.Barrier is { Value: > 0 }) return false;
            bool applied = false;
            foreach (var victim in victims)
            {
                if (victim.StunWt > 0 || victim.ActiveEffects.Any(active => active.Type == 939)) continue;
                victim.StunWt = duration;
                victim.IsStunned = false;
                victim.StunCount++;
                applied = true;
            }
            if (!applied) return false;
            stunnedWithSkill = true;
            Fire(11);
            return true;
        }

        private void ApplyStatus(SkillEffectDefinition effect, ClientActionPrediction cast)
        {
            // Eligibility and registration are different. Resistance and individual rolls are
            // not visible at ACT. Compare no registration with successful registration.
            var recipients = new List<ActorSnapshot>();
            foreach (var unit in Battle.Enemies.Where(a => !a.IsDead && !a.IsDefeated))
            {
                bool? selected = effect.Target switch
                {
                    2 => unit.Lane == targetLane,
                    4 => true,
                    20 => cast.SkillTargets.ContainsKey(unit.Lane),
                    21 => Math.Abs(unit.Lane - targetLane) <= 1,
                    27 => Math.Abs(unit.Lane - targetLane) <= 2,
                    _ => null
                };
                if (selected == false) continue;
                bool? applies = selected & Condition(effect, unit, rolling: true);
                if (applies == null) Partial($"异常 {effect.Type} 的条件 {effect.Apply} 未解析");
                if (applies == true) recipients.Add(unit);
            }
            if (recipients.Count == 0) return;
            if (effect.Type == 405)
                recipients.RemoveAll(p => p.StunWt > 0 || p.ActiveEffects.Any(f => f.Type == 939));
            if (recipients.Count == 0) return;
            StatusRoll = true;
            if (!statusHit) return;
            if (effect.Type == 405)
            {
                if (ForceStun(recipients, effect.Values[1])) Fire(25, after: effect.Type);
                return;
            }
            foreach (var unit in recipients)
            {
                if (effect.Type == 508) unit.ActiveEffects = AfterFrostbite(unit);
                Attach(unit, effect, Caster, effect.Values[0]);
            }
            Fire(16, after: effect.Type);
        }

        private int? HealingCount(SkillEffectDefinition e)
        {
            int[] v = e.Values;
            if (v[2] == 0) return 0;
            if (e.Type == 612) return DistinctTeamAttributeCount(Battle.Players, Caster, Caster.ActiveEffects);
            bool? Included(ActorSnapshot a) => e.Type switch
            {
                601 => ClientAttributeFormula.MatchesActorAttribute(a, v[1], false),
                605 => MatchesRace(a, v[1]),
                607 => MatchesAffiliation(a, v[1]),
                608 => ClientAttributeFormula.MatchesActorAttribute(a, v[1], false) | MatchesRace(a, v[3]),
                610 => ClientAttributeFormula.MatchesActorAttribute(a, v[1], false)
                    | ClientAttributeFormula.MatchesActorAttribute(a, v[3], false),
                613 => MatchesRace(a, v[1]) | MatchesAffiliation(a, v[3]),
                614 => (v[1] != 0 ? ClientAttributeFormula.MatchesActorAttribute(a, v[1], false) : false)
                    | (a.Unit.AttackKind == v[3]),
                _ => null
            };
            var members = Battle.Players.Select(Included).ToArray();
            return members.Any(n => n == null) ? null : members.Count(n => n == true);
        }

        private int? ExDrain(SkillEffectDefinition e) => e.Type == 712
            ? e.Values[0] * CountTeamAttributeOr(Battle.Players, e.Values[2], _ => false) : e.Values[0];

        private bool Apply(SkillEffectDefinition e, ActorSnapshot source, SisterSnapshot? sister = null)
        {
            int[] v = e.Values;
            if (e.Type == 759 && v.Length > 0) { Rush(Team.Rush + v[0]); return true; }
            if (e.Type == 704 && e.Apply == 0) { Enemy.Barrier = null; return true; }
            if (e is { Type: 6000, Target: 2, Apply: 0, TimeType: 0, Time: > 0, Values.Length: >= 5 })
            {
                Enemy.HasFlameWorld = true;
                Enemy.FlameWorld = ProjectEffect(e, source, 0);
                Enemy.FlameWorldInsideCount = Battle.Enemies.Count(a => a.RemainingNotes >= v[0]);
                return true;
            }
            if (e.Type is 601 or 605 or 607 or 608 or 610 or 612 or 613 or 614 && e.Apply == 0 && v.Length >= 4)
            {
                if (HealingCount(e) is not int count) { Partial("治疗目标属性尚未取得"); return false; }
                long Amount(int rate) => (long)Math.Ceiling(Team.MaxHp * ClientDamageFormula.BattleRate(rate, Divisor));
                long heal = Amount(v[0]) + count * Amount(v[2]);
                SettleRecovery(source, heal, sister == null);
                return true;
            }
            if (e.Type == 702 && v.Length >= 2 || e.Type == 712 && v.Length >= 3)
            {
                if (enemyExIssue != null) { Partial(enemyExIssue); return false; }
                int? amount = ExDrain(e);
                if (amount == null) { Partial("吸取 EX 所需的队伍属性不全"); return false; }
                int restored = 0;
                foreach (var victim in Battle.Enemies.Where(a => !a.IsDead && !a.IsDefeated &&
                    (e.Target == 4 || e.Target == 2 && a.Lane == targetLane)))
                {
                    bool? matches = Condition(e, victim);
                    if (matches == null) Partial("吸取 EX 的目标条件未知");
                    if (matches != true) continue;
                    int debit = Math.Min(Enemy.Ex, amount.Value);
                    Enemy.Ex -= debit;
                    restored += (int)Math.Ceiling(debit * ClientDamageFormula.BattleRate(v[1], Divisor));
                }
                int before = Team.EffectiveEx;
                Team.Ex = Math.Min(Team.MaxEx, Team.Ex + restored);
                if (Team.EffectiveEx > before)
                {
                    Events.Add($"吸收返还 EX +{Team.EffectiveEx - before}");
                    Fire(27, before, Team.EffectiveEx);
                }
                return true;
            }
            if (e is { Type: 732, Target: 1, Apply: 0 })
            {
                Team.Stun = Math.Max(0, Team.Stun - v[0]);
                Team.IsStunned = Team.Stun == 0;
                return true;
            }
            if (e is { Type: 308 or 318, Target: 1 })
            {
                var active = Condition(e);
                if (!active.HasValue) Partial("我方护盾的生效条件未知");
                if (active != true) return false;
                Team.Barrier = new BarrierSnapshot
                {
                    Type = e.Type, Time = e.Time, Release = v[3], SourceUnitId = source.Unit.Id, SourceLane = source.Lane,
                    Value = e.Type == 308 ? v[0] : (long)Math.Ceiling(source.MaxHp * ClientDamageFormula.BattleRate(v[0], Divisor))
                };
                return true;
            }
            if (e is { Type: 203, Target: 2 or 4 or 21 })
            {
                foreach (var victim in Battle.Enemies.Where(n => ClientEnemyMovement.Targets(e, n, targetLane)))
                {
                    if (ClientEnemyMovement.Destination(Battle, victim, victim.RemainingNotes, targetLane, source, sister, e) is not int destination)
                    {
                        Partial("强制位移的距离或免疫条件尚未确定");
                        continue;
                    }
                    if (destination == victim.RemainingNotes) continue;
                    if (Enemy.FlameWorld is { Values.Length: > 0 } world && Enemy.FlameWorldInsideCount.HasValue)
                    {
                        int edge = world.Values[0];
                        Enemy.FlameWorldInsideCount += (destination >= edge ? 1 : 0) - (victim.RemainingNotes >= edge ? 1 : 0);
                    }
                    victim.RemainingNotes = destination;
                }
                return true;
            }
            // Periodic recovery, awakening at the next timeline update and return positions
            // cannot change this committed group. Target 100 here reuses a displaced ally.
            if (e.Type is 200 or 201 or 202 or 602 or 609 or 611 or 705 or 706 or 719 or 724 or 731 or 735 or 741 or 743 or 748 or 754 or 757 or 758 or 760 or 737 or 738
                || e is { Type: 303 or 304, Target: 100 })
                return false;
            if (v.Length == 0 || e.Type is 414 or 389 or 30013 && v.Length < 2 || e.Type is 380 or 391 && v.Length < 5 ||
                e.Type is 360 or 399 or 415 or 362 or 364 or 420 or 30000 or 363 or 393 or 421 or 410 or 426 or 30007 && v.Length < 3)
            {
                Partial($"效果 {e.Type} 参数未取得");
                return false;
            }
            if (e is { Type: 405, Target: 39 or 40 or 41, Apply: 1, Values.Length: >= 2 } && e.ApplyRate >= Divisor)
                return RandomStun(e.Target - 37, v[1]);
            if (e is { Type: 405, Target: 2 or 4 or 21, Apply: 1, Values.Length: >= 2 } && e.ApplyRate >= Divisor)
                return ForceStun(Battle.Enemies.Where(a => e.Target == 4 ||
                    Math.Abs(a.Lane - targetLane) <= (e.Target == 21 ? 1 : 0)), v[1]);
            if (IsEnemyBuffRelease(e) && EnemyBuffReleaseProbability(e, Divisor) == 1)
            {
                foreach (var victim in Battle.Enemies.Where(a => e.Target == 4 || a.Lane == targetLane))
                {
                    if (!TryProjectEnemyBuffRelease(victim, out var result, out bool removesBarrier, out string issue))
                    {
                        Partial(issue);
                        continue;
                    }
                    victim.ActiveEffects = result.ActiveEffects;
                    victim.AttributeState = result.AttributeState;
                    if (removesBarrier) Enemy.Barrier = null;
                }
                return true;
            }
            if (e is { Type: 30057, Target: 1, Apply: 0, Values.Length: >= 2 })
            {
                var kept = Caster.ActiveEffects.Where(a => !CanCleanse(a)).ToArray();
                int released = Caster.ActiveEffects.Count - kept.Length;
                if (released == 0) return false;
                Caster.ActiveEffects = kept;
                int attack = Math.Min(released * v[0], v[1]);
                Attach(Caster, e, source, attack);
                Events.Add($"自身解除 {released} 项弱化 · ATK +{100d * attack / Divisor:0.##}%");
                return true;
            }
            if (e is { Type: 700, Apply: 0 or 10 or 16 or 27 or 39, Values.Length: > 0 } && v[0] == 0)
            {
                foreach (var ally in Battle.Players)
                {
                    var receives = Matches(ally, e);
                    if (receives == null) Partial("净化目标未确定");
                    if (receives == true) ally.ActiveEffects = ally.ActiveEffects.Where(a => !CanCleanse(a)).ToArray();
                }
                return true;
            }
            if (e is { Type: 603, Target: 26, Apply: 0 })
            {
                foreach (var a in Battle.Players.Where(a => a.StunWt > 0)) { a.StunWt = 0; a.IsStunned = false; }
                return true;
            }
            if (e is { Type: 604, Apply: 0 })
            {
                Team.Stun = Math.Min(Team.MaxStun, Team.Stun + v[0]);
                return true;
            }
            if (e is { Type: 716, Target: 1 } && v[0] is 331 or 433)
            {
                var release = Condition(e);
                if (!release.HasValue) Partial("自身状态解除条件未确定");
                if (release != true) return false;
                Caster.ActiveEffects = Caster.ActiveEffects.Where(a => a.Type != v[0]).ToArray();
                return true;
            }
            if (e is { Type: 30018, Target: 1, Apply: 70 })
            {
                Events.Add("回位时按最近敌方位置调整 CT");
                return false;
            }
            if (e is { Type: 302, Target: 1, Apply: 68 })
                return false; // The caster has finished acting. Its own conditional speed affects the next turn.
            if (e is { Type: 413, Target: 2, Apply: 96 })
            {
                var active = Condition(e);
                if (active == null) Partial("魅惑所需的妄想等级未取得");
                if (active != true) return false;
                Attach(Target, e, source, 0, sister);
                Events.Add($"敌方 {Target.Lane + 1} 列 魅惑 {e.Time} CT");
                return true;
            }
            if (ClientSisterTriggers.IsFrontCharm(e))
            {
                // Target 58 keeps the first note at each distinct CT before sorting.
                // It uses the note position, independently of additional stun recovery.
                var front = Battle.Enemies.Where(a => !a.IsDead && !a.IsDefeated)
                    .OrderBy(a => a.RemainingNotes).ThenBy(a => EnemyOrder(a.Lane)).FirstOrDefault();
                if (front == null) return false;
                Attach(front, e, source, 0, sister);
                Events.Add($"敌方 {front.Lane + 1} 列 魅惑 {e.Time} CT");
                return true;
            }
            if (e is { Target: 59, Apply: 0, Type: 404 or 725 } && e.TargetValues.ElementAtOrDefault(0) == 1)
            {
                if (ClientSisterTriggers.FirstStunnedLane(Battle, _ => false) is not int lane)
                {
                    Partial("眩晕标记需确认首个目标");
                    return false;
                }
                var recipient = Battle.Enemies.First(e => e.Lane == lane);
                if (e.Type == 725) recipient.StunWt += v[0];
                else Attach(recipient, e, source, v[0], sister);
                return true;
            }
            if (e.Type is 335 or 755)
            {
                bool charged = false;
                bool newlyCharged = false;
                foreach (var ally in Battle.Players.Where(a => !a.IsDead && !a.IsDefeated))
                {
                    var receives = Matches(ally, e);
                    if (receives == null) Partial("蓄力目标未确定");
                    if (receives != true) continue;
                    newlyCharged |= (ally.NoteStatus & 6) == 0;
                    if (e.Type == 755)
                    {
                        Attach(ally, e, source, v[0], sister);
                        ally.NoteStatus = (ally.NoteStatus & ~2) | 4;
                    }
                    else if ((ally.NoteStatus & 4) == 0) ally.NoteStatus |= 2;
                    charged = true;
                }
                if (charged) Events.Add(e.Type == 755 ? "赋予超蓄力" : "赋予蓄力");
                if (newlyCharged && sister == null) Fire(20);
                return charged;
            }
            bool hostile = e.Target is 2 or 4 or 21 or 27;
            if (hostile && e.Apply == 91 && e.Type == 417)
            {
                if (ClientFlameWorldFormula.GetInsideCount(Enemy) == 0) return false;
                if (Enemy.FlameWorld?.Values is not { Length: > 0 } field)
                {
                    Partial("焔界范围未取得");
                    return false;
                }
                var inside = Battle.Enemies.Where(t => !t.IsDead && !t.IsDefeated && t.RemainingNotes >= field[0]).ToArray();
                foreach (var t in inside) Attach(t, e, source, v[0]);
                if (inside.Length > 0) Events.Add("敌方附加全属性弱点");
                return inside.Length > 0;
            }
            int? value;
            if (e.Type is 361 or 368 && v.Length >= 2)
            {
                if (enemyExIssue != null) { Partial(enemyExIssue); return false; }
                if (!Battle.Players.Any(a => Matches(a, e) == true)) return false;
                int debit = e.Type == 361 ? (int)Math.Ceiling(Enemy.Ex * ClientDamageFormula.BattleRate(v[0], Divisor))
                    : Math.Min(Enemy.Ex, v[0]);
                Enemy.Ex -= debit;
                value = debit * v[1];
                if (value == 0) return false;
            }
            else value = GrantValue(e);
            if (value == 0 && e.Type is 366 or 30017 or 30050) return false;
            if (value == null)
            {
                Partial($"后续效果 {e.Type} 需实况确认");
                return false;
            }
            var recipients = new List<int>();
            foreach (var unit in hostile ? Battle.Enemies : Battle.Players)
            {
                if (unit.IsDead || unit.IsDefeated) continue;
                bool? match = hostile ? (e.Target switch
                {
                    2 => unit.Lane == targetLane,
                    21 => Math.Abs(unit.Lane - targetLane) <= 1,
                    27 => Math.Abs(unit.Lane - targetLane) <= 2,
                    _ => true
                }) & Condition(e, unit) : Matches(unit, e);
                if (match is null) Partial($"效果 {e.Type} 的目标或条件 {e.Target}/{e.Apply}");
                if (match != true) continue;
                Attach(unit, e, source, value.Value, sister);
                recipients.Add(unit.Lane + 1);
            }
            bool applied = recipients.Count > 0;
            if (applied && DescribeGrant(Battle, hostile, e.Type, value.Value, recipients,
                e.Type == 414 ? v[1] : 0) is { } message)
                Events.Add(message);
            return applied;
        }

        internal static string? DescribeGrant(BattleSnapshot battle, bool hostile, int type, int value,
            IReadOnlyList<int> recipients, int stunFactor)
        {
            if (type == 417) return "敌方附加全属性弱点";
            if (type == 414)
                return $"目标标记 · 易伤 +{100d * value / battle.Calculation.CorrectionDivisor:0.##}% · 普攻扣晕 ×{stunFactor}";
            if (value <= 0) return null;
            string group = hostile ? "敌方" : "我方";
            string scope = recipients.Count == (hostile ? battle.Enemies.Count : battle.Players.Count)
                ? (hostile ? "敌全体" : "全队") : $"{group} {string.Join("、", recipients)} 列";
            if (type == 413) return $"{scope} 魅惑 {value} CT";
            if (type is 338 or 350 or 352 or 30028 or 30050 or 30062 or 30064 or 30065) return $"{scope} EX 消耗 −{value}";
            if (type == 339) return $"{scope} EX 上升 +{value}";
            string label = type switch
            {
                301 or 321 or 326 or 341 or 364 or 365 => "暴击率",
                357 or 366 or 373 or 374 or 382 or 30000 or 30007 or 30010 or 30017 or 30042 or 30060 => "暴伤",
                404 or 410 or 419 or 420 or 421 or 422 or 426 or 428 or 432 or 441 => "易伤",
                400 => "ATK", 401 => "暴击率", 402 => "行动 CT", 403 => "重量",
                337 => "引用 ATK",
                30034 or 30059 => "眩晕增伤",
                _ when ClientSisterTriggers.IsAttackRate(type) => "ATK",
                _ => ""
            };
            if (label.Length == 0) return null;
            string sign = type is 400 or 401 or 403 ? "−" : "+";
            return $"{scope} {label} {sign}{100d * value / battle.Calculation.CorrectionDivisor:0.##}%";
        }

        private void Attach(ActorSnapshot recipient, SkillEffectDefinition effect,
            ActorSnapshot source, int value, SisterSnapshot? sister = null)
        {
            EffectSnapshot next = ProjectEffect(effect, source, value);
            if (effect.Type == 30058) next.RushBaseCount = Team.Rush;
            next.Target = effect.Target;
            next.TargetValues = effect.TargetValues;
            next.Apply = effect.Apply;
            next.ApplyValues = effect.ApplyValues;
            next.ApplyRate = effect.ApplyRate;
            if (sister is not null) { next.SourceUnitId = sister.Unit.Id; next.SourceSisterId = sister.Unit.Id; next.SourceLane = null; }
            IEnumerable<EffectSnapshot> current = recipient.ActiveEffects;
            if (effect.Type is 413 or 443 or 30014 or 375 or 367 or 414 or 416 or 417 or 425 or 429 or 430 or 434 or 435 or 436 or 356 or 359 or 30022)
                current = current.Where(a => a.Type != effect.Type && !(effect.Type == 375 && a.Type == 30008));
            recipient.ActiveEffects = current.Append(next).ToArray();
            if (effect.Type == 367)
            {
                next.Values = (int[])effect.Values.Clone();
                next.Values[0] = value;
                next.SkillEffectValue = 0;
                recipient.AttributeState = new AttributeSnapshot { AdditionalAttribute = value };
            }
        }
    }
}

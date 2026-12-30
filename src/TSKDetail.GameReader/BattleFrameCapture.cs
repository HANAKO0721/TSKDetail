using TKS.SceneManagement;
using TSKDetail.Core;
using static TSKDetail.GameReader.GameSkillCapture;

namespace TSKDetail.GameReader;

internal sealed partial class BattleFrameCapture
{
    private static readonly int[] TeamAffinityFields = { 1008 };

    private TSKBattleManager? manager;
    private TKS.Network.Domain.BattleStartResultEntity? lastBattleData;
    private long battleInstance;

    internal BattleSnapshot? Read(string clientVersion, DateTimeOffset capturedAt, bool force, out bool unchanged, out string? issue)
    {
        unchanged = false;
        active = null;
        issue = null;
        var presenter = SceneController.CurrentPresenter;
        var elements = presenter?.IPresenterElementsModel?.TryCast<BattlePresenterElementsModel>();
        if (elements is null || !manager || manager!.presenter is not { } prior ||
            !Il2CppSystem.Object.ReferenceEquals(prior, elements))
        {
            manager = null;
            LeaveBattle();
            if (elements is null)
            {
                ObserveFormation(presenter);
                return null;
            }
            manager = FindManager(elements);
        }

        if (manager && manager!.scene != TSKBattleManager.BattleScene.Main)
        {
            if (manager.scene is TSKBattleManager.BattleScene.Result or TSKBattleManager.BattleScene.ResultWait)
                return ReadFinalScore(capturedAt, force, out unchanged);
            // Keep one observation stream through the EndConnect handoff.
            unchanged = lastRoster != null && !manager.isRetire && manager.scene is
                TSKBattleManager.BattleScene.Finish or TSKBattleManager.BattleScene.Fade or
                TSKBattleManager.BattleScene.EndConnect or TSKBattleManager.BattleScene.EndConnectWait;
            if (manager.scene is TSKBattleManager.BattleScene.Retire or TSKBattleManager.BattleScene.Rematch
                or TSKBattleManager.BattleScene.ReStart or TSKBattleManager.BattleScene.ReStartWait)
                LeaveBattle();
            else
                lastAction = default;
            return null;
        }

        if (manager?.battleMain is not { } main || !main)
        {
            issue = "等待当前战场初始化";
            return null;
        }

        var data = main.battleData;
        var attack = main.battleAttack;
        var command = main.commandSelect;
        var playerTeam = main.playerTeam;
        var enemyTeam = main.enemyTeam;
        int scene = (int)main.scene;
        int mode = (int)main.battleMode;
        if (scene is 0 or 1 or 2 or 26 or 28 or 31)
        {
            unchanged = scene == 28 && !manager.isRetire && lastRoster != null;
            if (scene is 26 or 31) LeaveBattle();
            else lastAction = default;
            return null;
        }
        if (mode is < 1 or > 7)
        {
            issue = "当前战斗模式尚待支持";
            return null;
        }
        if (data is null || attack is null || command is null || playerTeam is null || enemyTeam is null)
        {
            issue = "战场尚未同时取得 battleData、battleAttack、commandSelect 或双方队伍";
            return null;
        }

        if (lastBattleData is null || !Il2CppSystem.Object.ReferenceEquals(data, lastBattleData) ||
            stage!.Round != elements.Round || stage.StageId != elements.StageID || resultPublished)
        {
            stage = ReadStage(elements, data);
            lastBattleData = data;
            lastRoster = null;
            resultPublished = false;
            battleInstance++;
        }

        int wave = stage!.ActiveWave(main.nowWave, scene), turn = main.turnCount, frame = main.noteFrameCount;
        int leader = command.SelectLeaderIndex, target = command.SelectTargetIndex;
        int attackTeam = (int)main.attackTeam;
        active = main;
        var action = ObserveAction(main);
        if (!force && scene == 9 && action == lastAction && capturedAt < refreshCommand)
        {
            unchanged = true;
            return null;
        }
        var snapshot = new BattleSnapshot
        {
            CapturedAt = capturedAt,
            ClientVersion = clientVersion,
            ManagedReaderVersion = GameReaderPlugin.PluginVersion,
            RuleChanges = BattleRuleCatalog.Changes,
            GameProcessId = Environment.ProcessId,
            BattleInstance = battleInstance,
            Scene = scene,
            Wave = wave,
            Turn = turn,
            Frame = frame,
            TargetId = main.targetId,
            BattleMode = mode,
            QuestName = data.quest_name,
            StageName = data.stage_name,
            Stage = stage,
            Results = ReadResults(),
            EnemyArrivalLanes = ReadList(main.arriveEnemyNoteList, n => n.LaneId),
            AttackTeam = attackTeam,
            LeaderId = main.leaderId,
            ManagedAttack = new ManagedAttackSnapshot
            {
                CanSkill = attack.canSkill,
                SelectionLane = action.PickerLane,
                VisibleSlots = action.Buttons,
                UsingEx = attack.useExSkill,
                ExSkillIndex = attack.useExSkillIndex,
                AttackerCount = attack.attackerCount,
                Attackers = attack.attackerList is { } attackers ? ReadList(attackers, ReadNoteReference) : null,
                UnisonAttackers = attack.attackerUnisonList is { } group ? ReadList(group, ReadNoteReference) : null,
                Target = ReadNoteReference(attack.targetNote)
            },
            IsTutorialPlay = attack.isTutorialPlay,
            TutorialPhase = (int)attack.tutorialPhase,
            Command = new CommandSnapshot
            {
                Type = (int)command.nowCommandType,
                IsSelecting = command.isSelect,
                LeaderIndex = leader,
                TargetIndex = target,
                LeaderLane = leader >= 0 && command.playerNotes is { } players && leader < players.Length
                    ? players[leader]?.LaneId : null,
                TargetLane = target >= 0 && command.enemyNotes is { } enemies && target < enemies.Count
                    ? enemies[target]?.LaneId : null,
                ArrivalLanes = (scene is 8 or 9 or 10 or 11 && attackTeam == 0 || scene is 12 or 13)
                    ? (main.arrivePlayerNoteList is { } arrivals ? ReadList(arrivals, note => note.LaneId) : null)
                    : Array.Empty<int>()
            },
            Calculation = ReadCalculation(data.battle_config),
            FieldEffects = ReadFields(),
            Players = ReadList(main.activePlayerNotes, note => GameActorCapture.Read(note, player: true, playerRush: action.Rush)),
            Enemies = ReadList(main.activeEnemyNotes, note => GameActorCapture.Read(note, player: false)),
            Sisters = ReadList(main.PlayerSisterUnitList, ReadSister)
        };

        if (attack.enemyList is { Count: > 0 } skillEnemies)
        {
            int? firstLane = EnemyLane(skillEnemies[0], snapshot.Enemies);
            snapshot.FirstSkillEnemyLane = firstLane;
            if (firstLane.HasValue && attackTeam == 0 && scene is 10 or 11 && attack.useExSkill)
            {
                var order = ReadList(skillEnemies, enemy => EnemyLane(enemy, snapshot.Enemies));
                if (order.All(lane => lane.HasValue))
                    snapshot.SkillEnemyLaneOrder = order.Select(lane => lane!.Value).ToArray();
            }
        }

        snapshot.PlayerTeam = ReadTeam(playerTeam, snapshot, player: true, attack.PlayerRushCount);
        snapshot.EnemyTeam = ReadTeam(enemyTeam, snapshot, player: false, attack.EnemyRushCount);
        if (snapshot.FieldEffects is null)
            issue = "当前场地效果尚未取得";
        else if (snapshot.PlayerTeam.WeakHpState is null || snapshot.EnemyTeam.WeakHpState is null)
            issue = "当前 Weak 锁血与击破过渡尚待核对";
        refreshCommand = capturedAt.AddSeconds(1);
        lastAction = action;
        if (snapshot.Players.Count > 0 && snapshot.Enemies.Count > 0) lastRoster = snapshot;
        return snapshot;
    }

    internal static ManagedNoteReference? ReadNoteReference(TSKBattleNote? note)
    {
        if (!note || note!.UnitData is not { } unit) return null;
        return new ManagedNoteReference { Lane = note.LaneId, UnitId = unit.Id };
    }

    private static int? EnemyLane(TSKBattleNote? note, IReadOnlyList<ActorSnapshot> currentEnemies)
    {
        if (!note || note!.UnitData is not { } unit)
            return null;

        int lane = note.LaneId;
        return currentEnemies.Any(enemy => enemy.Lane == lane && enemy.Unit.Id == unit.Id) ? lane : null;
    }

    private static bool MatchesCurrent(TSKBattleManager? candidate, BattlePresenterElementsModel elements) =>
        candidate && candidate!.scene is
            TSKBattleManager.BattleScene.Main or
            TSKBattleManager.BattleScene.Finish or
            TSKBattleManager.BattleScene.Fade or
            TSKBattleManager.BattleScene.EndConnect or
            TSKBattleManager.BattleScene.EndConnectWait or
            TSKBattleManager.BattleScene.Result or
            TSKBattleManager.BattleScene.ResultWait or
            TSKBattleManager.BattleScene.ReStart or
            TSKBattleManager.BattleScene.ReStartWait &&
        candidate.presenter is { } presenter && Il2CppSystem.Object.ReferenceEquals(presenter, elements);

    private static TSKBattleManager? FindManager(BattlePresenterElementsModel elements)
    {
        TSKBattleManager? found = null;
        foreach (TSKBattleManager candidate in UnityEngine.Object.FindObjectsOfType<TSKBattleManager>())
        {
            if (!MatchesCurrent(candidate, elements))
                continue;
            if (found is not null)
                return null;
            found = candidate;
        }
        return found;
    }

    private static CalculationParameters ReadCalculation(TKS.Network.Domain.BattleStartBattleConfigEntity? config) => new()
    {
        ProbabilityDivisor = CommonConstants.ProbabilityFraction,
        CorrectionDivisor = CommonConstants.BattleCorrectionRateFraction,
        RushBaseRate = TSKBattleCalculationManager.RushBaseRate,
        SkillGaugeBits = TSKBattleUtility.SkillGaugeBit?.ToArray(),
        SkillGaugeGains = TSKBattleUtility.SKILL_GAUGE_UP_VALUE?.ToArray(),
        BoostRate = TSKBattleCalculationManager.BoostRate,
        RushCorrections = ReadArray(TSKBattleCalculationManager.RushCorrectionList, correction => new RushCorrection
        {
            Minimum = correction.min_rush_count, Maximum = correction.max_rush_count, Rate = correction.rising_value
        }),
        AttributeOffsets = TSKBattleCalculationManager.ATTRIBUTE_OFFSET?.ToArray() ?? Array.Empty<float>(),
        UnisonOffsets = TSKBattleCalculationManager.UNISON_OFFSET?.ToArray() ?? Array.Empty<float>(),
        RumbleOffsets = TSKBattleCalculationManager.RUMBLE_OFFSET?.ToArray() ?? Array.Empty<float>(),
        NormalDownRecoveryOffsets = TSKBattleCalculationManager.DOWN_NORMAL_RECOVERY_OFFSET?.ToArray(),
        PlayerAbilityCompatibilities = ReadArray(TSKBattleUtility.PlayerAbilityCompatibilities,
            row => row.Select(value => (int)value).ToArray()),
        EnemyAbilityCompatibilities = ReadArray(TSKBattleUtility.EnemyAbilityCompatibilities,
            row => row.Select(value => (int)value).ToArray()),
        SpeedSettingAtStart = config?.speed,
        AutoSettingAtStart = config?.auto_battle
    };

    private static FieldEffectSnapshot[]? ReadFields()
    {
        // Read the instance already initialized by the battle, without invoking its lazy accessor.
        var fields = Singleton<TSKBattleSkillFieldEffect>.instance?.FieldEffect;
        return fields is null ? null : ReadList(fields, field => new FieldEffectSnapshot
        {
            Id = field.field_effect_id,
            Name = field.field_effect_name ?? "",
            Detail = field.detail ?? "",
            ConditionText = field.condition_text ?? "",
            TargetType = field.target_type,
            Condition = field.condition_type,
            ConditionValues = new[] { field.condition_value_1, field.condition_value_2 },
            Type = field.effect_type,
            Values = new[] { field.effect_value_1, field.effect_value_2, field.effect_value_3, field.effect_value_4, field.effect_value_5 }
        });
    }

    private static SumizomeSnapshot? ReadSumizome(TSKBattleTeam team)
    {
        if (team.Sumizome is not { Caster: { } caster, Data: { } data, Fronts: { } fronts } || !caster)
            return null;
        return new SumizomeSnapshot
        {
            CasterLane = caster.LaneId,
            CasterUnitId = caster.UnitData.Id,
            InitialFront = Math.Clamp(data.SkillValue4 > 0 ? data.SkillValue4 : data.SkillValue1, 0, 30),
            StunRatePerLevel = data.SkillValue3,
            Level = caster.SumiLv,
            // Fronts are indexed by team NoteList position, not by LaneId.
            Lanes = ReadList(team.NoteList, n => n.LaneId),
            Fronts = fronts.ToArray()
        };
    }

    private static TeamSnapshot ReadTeam(TSKBattleTeam team, BattleSnapshot snapshot, bool player, int rush)
    {
        var damage = team.addDamage;
        var weak = team.WeakGauge;
        var barrier = team.BarrierSkill;
        var world = team.FlameWorldArea is { } flame ? ReadEffect(flame) : null;
        var raceMembers = ReadTeamMembers(team, snapshot, player, out int[]? firstBrandValues, out List<int>? brandOwners);
        var brand = team.TeamSkill;
        ElementalBrandProgressSnapshot? brandProgress = null;
        if (brandOwners is { Count: > 0 } && brand?.Attributes is { } attributes)
        {
            var fragments = new int[attributes.Count];
            for (int index = 0; index < fragments.Length; index++)
                fragments[index] = (int)attributes[index];
            brandProgress = new ElementalBrandProgressSnapshot
            {
                MaxLevel = brand.MaxLevel,
                FragmentGoal = brand.FragmentMax,
                Fragments = fragments,
                OwnerLanes = brandOwners
            };
        }
        var weakData = ReadWeakGaugeRaw(weak);
        WeakGaugeSnapshot? phase = null;
        if (weakData?.Phases[0] is { Maximum: not null } current)
        {
            phase = ClientWeakGauge.FromPhase(current, weak!.SpBossNote is { } boss && boss ? boss.LaneId : null, weak.WeakGaugeValue);
            phase.IsWarning = weak.isWarning;
            phase.IsBroken = weak.isBreak;
            phase.FirstTeamLane = team.NoteList is { Count: > 0 } notes ? notes[0]?.LaneId : null;
            phase.WarningLimit = weak.checkValue;
            phase.WarningElapsedCt = weak.nowCT;
            phase.BreakElapsedCt = weak.breakCT;
        }
        return new TeamSnapshot
        {
            Hp = team.HP,
            Damage = new TeamDamageSnapshot
            {
                AddedDamage = damage is null ? null : ReadList(damage, value => value),
                QueueVersion = damage?._version,
                OneHitDamage = team.oneHitDamage,
                TotalDamage = team.totalDamage,
                TotalReceivedDamage = team.TotalRecivedDamage,
                TotalSkillBarrierDamage = team.TotalSkillBarrierDamage,
                TotalSkillDamage = team.TotalSkillDamage,
                SkillHitCount = team.SkillHitCount,
                TotalSkillCount = team.TotalSkillCount
            },
            MaxHp = team.MaxHP,
            RemainingDefeats = !player && snapshot.BattleMode == 5 ? team.DefeatCount : null,
            Stun = team.StunGauge,
            MaxStun = team.MaxStunGauge,
            Ex = team.SkillGauge,
            MaxEx = team.MaxSkillGauge,
            SkillSubEx = team.SkillEffectSubSkillGauge,
            FieldSubEx = team.FieleEffectSubSkillGauge,
            Rush = rush,
            IsStunned = team.IsStun,
            BarrierHp = team.BarrierHP,
            OverHealRate = team.OverHealRate,
            ActionCount = team.ActionCount,
            OverHealValue = team.OverHealValue,
            OverHealCount = team.OverHealCount,
            StunGaugeZeroCount = team.EnemyStunGaugeZeroCount,
            RumbleLoseStunCount = team.RumbleLoseStunCount,
            MagiTrickEx = team.magiTricExValue,
            BeforeSkillEx = team.BeforeSkillGage,
            UsedEx = team.UseSkillGauge,
            Resonance = ReadResonance(team),
            HasFlameWorld = world is not null,
            FlameWorld = world,
            Sumizome = ReadSumizome(team),
            WeakHpState = weakData == null ? new WeakHpSnapshot { DamageBlocked = weak != null && weak.isWarning } :
                phase == null ? null : ClientWeakGauge.ResolvePhase(weakData, phase),
            WeakGauge = phase,
            WeakGaugeRaw = weakData,
            Barrier = barrier is null ? null : new BarrierSnapshot
            {
                Type = (int)barrier.Type, Value = barrier.Value, Time = barrier.Time, Release = barrier.Release,
                CounterSkills = ReadList(barrier.SkillData, GameSkillCapture.Read),
                SourceLane = barrier.Note?.LaneId, SourceUnitId = barrier.Note?.UnitData?.Id
            },
            RaceMembers = raceMembers,
            FirstElementalBrandValues = firstBrandValues,
            ElementalBrandLevel = brand?.Level,
            ElementalBrandProgress = brandProgress,
            FlameWorldInsideCount = world is null || world.Values.Length == 0
                ? null : CountTeamNotes(team, note => note.UnitData is not null && note.noteCount >= world.Values[0]),
            UnisonCtMemberCount = (player ? snapshot.Players : snapshot.Enemies).Any(actor =>
                actor.IsUnisonActive == true && actor.ActiveEffects.Any(effect => effect.Type == 3011))
                ? CountTeamNotes(team, note => note.PrevNoteCount == 0 && note.noteView?.IsUnisonObject == true) : null
        };
    }


    private static WeakGaugeRawSnapshot? ReadWeakGaugeRaw(TSKBattleTeamWeakGauge? weak)
    {
        if (!weak || weak!.weakGaugeData is not { Count: > 0 } phases) return null;
        // The live list loses its first entry after recovery. The unit keeps the
        // original list, including the gauge IDs absent from the live phase type.
        var definitions = weak.SpBossNote?.UnitData?.WeakGaugeDataList;
        int start = (definitions?.Count ?? 0) - phases.Count;
        var items = new WeakGaugePhaseSnapshot?[phases.Count];
        for (int i = 0; i < items.Length; i++)
        {
            if (phases[i] is not { } phase) continue;
            var original = start >= 0 ? definitions![start + i] : null;
            items[i] = new WeakGaugePhaseSnapshot
            {
                GaugeId = original != null && original.weak_skill_id == phase.WeakSkillId &&
                    original.special_skill_id == phase.SpecialSkillId ? original.weak_gauge_id : null,
                Maximum = phase.Count, WeakSkillId = phase.WeakSkillId, SpecialSkillId = phase.SpecialSkillId,
                Detail = phase.Detail, RecoveryTime = phase.RecoveryTime, DecreaseLimit = phase.DecreaseLimit,
                Triggers = phase.Trigger is { } triggers
                    ? ReadList(triggers, trigger => trigger is null ? null : new WeakGaugeTriggerSnapshot
                    {
                        Type = trigger.warning_trigger_type, Value1 = trigger.warning_trigger_value_1,
                        Value2 = trigger.warning_trigger_value_2, Value3 = trigger.warning_trigger_value_3,
                        WarningText = trigger.warning_trigger_text, DecreaseConditionText = trigger.decrease_condition_text
                    }) : null,
                Decreases = ReadList(phase.Decrease, rule => new WeakGaugeDecreaseSnapshot
                {
                    Type = rule.decrease_type, Value = rule.decrease_value_1, MatchBits = rule.decrease_value_2,
                    Value3 = rule.decrease_value_3, Count = rule.decrease_count
                }),
                CoefficientTypes = ReadList(phase.DecreaseCoefficients, c => c.decrease_coefficient_type),
                CoefficientRates = ReadList(phase.DecreaseCoefficients, c => c.decrease_coefficient_value_1),
                SpecialTriggers = ReadList(phase.GreatTechniqueTrigger, t => new WeakTechniqueTrigger
                {
                    Type = t.great_technique_trigger_type, Value = t.great_technique_trigger_value_1
                })
            };
        }
        return new WeakGaugeRawSnapshot { IsPreBreak = weak.isPreBreak, Phases = items };
    }

    private static TeamRaceMemberSnapshot[]? ReadTeamMembers(TSKBattleTeam team, BattleSnapshot snapshot, bool player,
        out int[]? firstBrandValues, out List<int>? brandOwners)
    {
        firstBrandValues = null;
        brandOwners = null;
        if (team.NoteList is not { } notes)
            return null;

        bool orderedEffectsAvailable = true;
        int[] firstBrand = Array.Empty<int>();
        List<int>? owners = null;

        IReadOnlyList<ActorSnapshot> actors = player ? snapshot.Players : snapshot.Enemies;
        var members = new List<TeamRaceMemberSnapshot>(notes.Count);
        foreach (TSKBattleNote note in notes)
        {
            if (note == null || note.UnitData is not { } unit)
                continue;
            ActorSnapshot actor = actors.FirstOrDefault(value => value.Lane == note.LaneId && value.Unit.Id == unit.Id)
                ?? GameActorCapture.Read(note, player);
            if (note.SkillEffectList is { } orderedEffects)
            {
                // A team owns its Note order, and each Note owns its active effect order.
                foreach (TSKBattleSkillData effect in orderedEffects)
                {
                    if (effect is null || (int)effect.Type != 5000)
                        continue;
                    if (firstBrand.Length == 0)
                        firstBrand = new[] { effect.SkillValue1, effect.SkillValue2 };
                    (owners ??= new List<int>()).Add(note.LaneId);
                }
            }
            else
            {
                orderedEffectsAvailable = false;
            }
            bool allAttributes = actor.ActiveEffects.Any(effect => effect.Type == 30006);
            var member = new TeamRaceMemberSnapshot
            {
                BaseRace = actor.Unit.Camp,
                MainAttribute = actor.Unit.Attribute,
                AdditionalRace = actor.RaceState?.AdditionalRace,
                AdditionalAttribute = actor.AttributeState?.AdditionalAttribute,
                MatchesAllRaces = false,
                MatchesAllAttributes = allAttributes
            };
            if (actor.Unit.Affiliations?.Any(value => value > 0) == true)
            {
                if (ClientFieldEffects.TryGetApplicableFields(snapshot, actor, player, TeamAffinityFields, out var fields, out _))
                {
                    foreach (var field in fields) actor.StarPowerMask |= field.Values[0];
                    member.MatchesAllRaces = (actor.StarPowerMask & 2) != 0;
                    member.MatchesAllAttributes = allAttributes || fields.Any(field => (field.Values[0] & 1) != 0);
                }
                else
                {
                    member.MatchesAllRaces = null;
                    member.MatchesAllAttributes = allAttributes ? true : null;
                }
            }
            members.Add(member);
        }
        if (orderedEffectsAvailable)
        {
            firstBrandValues = firstBrand;
            brandOwners = owners;
        }
        return members.ToArray();
    }

    private static int? CountTeamNotes(TSKBattleTeam team, Func<TSKBattleNote, bool> included)
    {
        if (team.NoteList is not { } notes)
            return null;
        int count = 0;
        foreach (TSKBattleNote note in notes)
            if (note && included(note))
                count++;
        return count;
    }

    private static SisterSnapshot ReadSister(TSKBattleSisterUnit sister)
    {
        var skills = sister.UnitData.SisterActiveSkillData;
        var increases = skills is { Count: > 0 } ? skills[0]?.increase : null;
        SisterGaugeIncreaseRule[]? rules = increases is null ? null : ReadArray(increases, rule => new SisterGaugeIncreaseRule
        {
            Event = rule.condition_type, ConditionValue = rule.condition_value,
            Minimum = rule.value_1, MaximumExclusive = rule.value_2
        });
        var normals = rules?.Where(rule => rule.Event == 1);
        return new SisterSnapshot
        {
            Gauge = sister.ActiveSkillGaugeNow,
            MaxGauge = sister.ActiveSkillGaugeMax,
            SkillUses = sister.ActiveSkillUsesCount,
            GaugeIncreaseRules = rules,
            NormalAttackGaugeGainMinimum = normals?.Sum(rule => rule.Minimum),
            NormalAttackGaugeGainMaximum = normals?.Sum(rule => rule.MaximumGain()),
            NormalAttackGaugeGainRuleCount = normals?.Count(),
            Unit = GameActorCapture.ReadUnit(sister.UnitData)
        };
    }

    private void LeaveBattle()
    {
        lastBattleData = null;
        lastRoster = null;
        stage = null;
        lastAction = default;
        resultPublished = false;
    }
}


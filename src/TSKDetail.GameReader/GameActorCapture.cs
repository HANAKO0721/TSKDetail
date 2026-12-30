using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TKS.Network.Domain;
using TSKDetail.Core;
using static TSKDetail.GameReader.GameSkillCapture;

namespace TSKDetail.GameReader;

internal static class GameActorCapture
{
    internal static ActorSnapshot Read(TSKBattleNote note, bool player, int? playerRush = null)
    {
        // This reflects the same active note icon used to count linked lanes in the battle view.
        bool? unison = note.noteView?.IsUnisonObject;
        return new ActorSnapshot
        {
            Lane = note.LaneId,
            Unit = ReadUnit(note.UnitData),
            ObservedPanel = playerRush is int rush && !note.isDead && !note.isDefeat ? new ObservedPanelSnapshot
            {
                BaseAttack = note.GetBaseAttack(), Attack = note.GetAttack(false), Critical = note.GetCritical(),
                CriticalMultiplier = TSKBattleCalculationManager.CriticalOffset(true, note, 0, rush),
                Rush = rush, Weight = note.GetWeight()
            } : null,
            NoteBattleMode = (int)note.BattleMode,
            ForceStunSource = note.ForceStunTriggerSource,
            ForceStunAttacker = BattleFrameCapture.ReadNoteReference(note.ForceStunTriggerAttacker),
            CollapseCount = note.collapseData?.Count,
            ExplosionLevel = note.isExplosion ? note.explosionLv : null,
            ExplosionMax = note.explosionMax,
            ExCritical = note.isExCritical,
            KnockBack = note.knockBackCount,
            ExKnockBack = note.knockBackCount_ex,
            ReservedBomb = note.IsReserveBombSkill,
            ReservedShb = note.IsReserveShbSkill,
            ReservedMagicMist = note.IsReserveMagicMistSkill,
            MagicMist = note.IsMagicMist,
            EnemyAbilities = player ? null : ReadList(note.EnemyAbilityList, ability =>
                new PassiveSnapshot { IsExecuting = ability.isExecute, Effect = ability.GetSkillData is { } e ? ReadEffect(e) : null }),
            Hp = note.CurrentHP,
            MaxHp = note.MaxHP,
            IsDead = note.isDead,
            IsDefeated = note.isDefeat,
            IsStunned = note.isStunNow,
            IsModeAlt = note.isApolloModeChange,
            StunWt = note.StunWT,
            StunCount = note.StunCount,
            NormalStunCount = note.NormalStunCount,
            DominationLevel = note.dominationLevel,
            MajestyCount = note.majestyData?.Count,
            IsUnisonActive = unison,
            IsMochi = note.isMochi,
            MochiCount = note.mochiCount,
            IsNoteTutorial = note.isTutorialPlay,
            RaceState = new RaceSnapshot { AdditionalRace = note.SubRace?.SkillValue1 },
            AttributeState = new AttributeSnapshot { AdditionalAttribute = note.SubAttrbute?.SkillValue1 },
            TenkeiState = new TenkeiSnapshot
            {
                Enabled = note.isTenkei,
                Level = note.tenkeiLv,
                MaxLevel = note.tenkeiMax,
                IncreaseByEnemyStun = note.tenkeiUpCount,
                DamageRatePerLevel = note.tenkeiDamageRate,
                PendingIncrease = note.tenkeiPendingUp
            },
            Reincarnation = new ReincarnationSnapshot
            {
                Enabled = note.isReincarnation,
                Level = note.reincarnationLv,
                Maximum = note.reincarnationMax,
                AwakeningIncrement = note.reincarnationUpCount
            },
            Delusion = new DelusionSnapshot
            {
                Enabled = note.isDelusion,
                Level = note.delusionLv,
                Maximum = note.delusionMax,
                AwakeningIncrement = note.delusionUpCount
            },
            Craving = new CravingSnapshot
            {
                Enabled = note.isCraving,
                Level = note.cravingLv,
                Maximum = note.cravingMax,
                RushInterval = note.cravingRushInterval,
                RushAccumulated = note.cravingRushAccum
            },
            HolyBell = new HolyBellSnapshot
            {
                Enabled = note.isHolyBell,
                Level = note.holyBellLv,
                Maximum = note.holyBellMax
            },
            // The game fixes these values for the duration of the current skill.
            Renki = note.isRenki ? note.RenkiForSkill : null,
            RenkiMaximum = note.renkiMax,
            SumiLevel = note.isSumiLv ? note.SumiLvForApply : null,
            SumiMaximum = note.sumiLvMax,
            LastSumiFronts = note.SumiLastFronts?.ToArray(),
            PresentNotes = ReadPresentNotes(note.presentList),
            NoteStatus = note.noteStatus,
            ActionCount = note.TurnCount,
            Ct = note.CT,
            RemainingNotes = note.noteCount,
            CurrentSpeed = note.CurrentSpeed,
            SelectedSkillId = note.SelectSkillID,
            SkillCooldowns = new[] { note.SkillCoolTime1, note.SkillCoolTime2, note.SpecificSkillCoolTime1, note.SpecificSkillCoolTime2 },
            SkillUseCounts = ReadCounts(note.SkillCount),
            Awakening = ReadAwakening(note.SpecificSkillData),
            DefenceCorrection = ReadDefence(note.DeffenceCorrection),
            ActiveEffects = ReadList(note.SkillEffectList, ReadEffect),
            PassiveEffects = ReadList(note.PassiveSkillList, ReadPassive),
            QueuedEffects = ReadList(note.StackNextActionAddSkillEffectList, ReadEffect)
        };
    }

    internal static UnitParameters ReadUnit(TSKBattleUnit unit) => new()
    {
        Id = unit.Id,
        IllustId = unit.IllustId,
        RumbleWinWt = unit.RumbleWinWt,
        RumbleLoseWt = unit.RumbleLoseWt,
        CharacterName = unit.CharacterName ?? "",
        UnitName = unit.UnitName ?? "",
        AttackKind = unit.AttackKind,
        Attribute = unit.AttrType,
        Camp = unit.Camp,
        Role = unit.Role,
        InitialEx = unit.InitExGauge,
        MaxEx = unit.MaxExGauge,
        ExGain = unit.ExGaugeRate,
        Hp = unit.HP,
        Attack = unit.Attack,
        Critical = unit.Critical,
        InitialCtMinimum = unit.InitMinWt,
        InitialCtMaximum = unit.InitMaxWt,
        CtMinimum = unit.MinWt,
        CtMaximum = unit.MaxWt,
        ChargeWt = unit.ChargeWt,
        ChargeExRate = unit.ChargeExRate,
        ChargeAttackExRate = unit.ChargeAttackExRate,
        Size = unit.Size,
        Weight = unit.Weight,
        DownRecoveryTime = unit.DownRecoveryTime,
        DownRecoveryType = unit.DownRecoveryType,
        BadStatusResistance = ReadResistance(unit.ResistData),
        SkillCost = unit.SkillCost,
        Affiliation = unit.Affiliation,
        Affiliations = ReadList(unit.AffiliationList, value => value),
        Skills = ReadList(unit.ExSkillData, GameSkillCapture.Read),
        EquipmentSkills = ReadList(unit.EquipSkillData, GameSkillCapture.Read),
        EnemySkills = ReadList(unit.EnemySkillData, GameSkillCapture.Read),
        SpecificSkills = ReadList(unit.SpecificExSkillData, GameSkillCapture.Read),
        SpecificGauge = ReadSpecificGauge(unit.SpecificGaugeData),
        SisterActiveSkills = ReadList(unit.SisterActiveSkillData, GameSkillCapture.Read),
        SisterSupportSkills = ReadList(unit.SisterSupportSkillData, GameSkillCapture.Read),
        WeakGaugeSkills = ReadList(unit.WeakGaugeSkillData, GameSkillCapture.Read),
        WeakGaugeSpecialSkills = ReadList(unit.WeakGaugeSpSkillData, GameSkillCapture.Read)
    };

    private static PresentNoteSnapshot[]? ReadPresentNotes(Il2CppSystem.Collections.Generic.List<TSKBattleNote.PresentData>? list)
    {
        if (list is null || list.Count == 0)
            return null;
        var items = new List<PresentNoteSnapshot>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not { } entry)
                continue;
            TSKBattleNote? caster = entry.caster;
            bool hasCaster = caster;
            items.Add(new PresentNoteSnapshot
            {
                Id = entry.id,
                Position = entry.position,
                CasterLane = hasCaster ? caster!.LaneId : -1,
                CasterUnitId = hasCaster ? caster!.UnitData?.Id ?? 0 : 0,
                IsReserved = entry.isReserve,
                Effect = entry.skillData is { } skill ? ReadEffect(skill) : null
            });
        }
        return items.Count > 0 ? items.ToArray() : null;
    }

    private static int[] ReadCounts(Il2CppStructArray<int>? counts)
    {
        if (counts is null || counts.Length == 0)
            return Array.Empty<int>();
        var result = new int[counts.Length];
        for (int i = 0; i < result.Length; i++)
            result[i] = counts[i];
        return result;
    }

    private static AwakeningSnapshot? ReadAwakening(TSKBattleSpecificSkillData? state) =>
        state is null ? null : new AwakeningSnapshot
        {
            IsAwakened = state.isAwakening,
            Gauge = state.NowGauge,
            MaxGauge = state.MaxGauge,
            Uses = state.AwakeCount,
            Releases = state.ReleaseAwakeCount, Ct = state.ct, Turn = state.turn
        };

    private static DefenceCorrection? ReadDefence(BattleStartDeffenceCorrection? defence) =>
        defence is null ? null : new DefenceCorrection
        {
            StunResistRate = defence.stun_resist_rate,
            RushRetentionRate = defence.rush_retention_rate,
            RushDecreaseCount = defence.rush_decrease_count,
            AttackStunGaugeDecreaseRate = defence.attack_stun_gauge_decrease_rate,
            AttackStunGaugeDecrease = defence.attack_stun_gauge_decrease,
            TakenDamageExGaugeIncrease = defence.taken_damage_ex_gauge_increase
        };

    private static BadStatusResistanceSnapshot? ReadResistance(BattleStartResistData? resistance) =>
        resistance is null ? null : new BadStatusResistanceSnapshot
        {
            Poison = resistance.poison,
            Paralysis = resistance.paralysis,
            Confusion = resistance.confusion,
            Atrophy = resistance.atrophy,
            Seal = resistance.seal,
            Burn = resistance.burn,
            Frostbite = resistance.flostbite
        };
}

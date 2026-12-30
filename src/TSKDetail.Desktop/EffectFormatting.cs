using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal sealed record EffectDisplayRow(string Title, string Detail, bool IsSummaryCandidate = false);

internal static class EffectFormatting
{
    internal static EffectDisplayRow[] BuildRows(BattleSnapshot battle, ActorSnapshot actor,
        IReadOnlyDictionary<ulong, ObservedExEffectSource>? observedExSources = null)
    {
        int divisor = battle.Calculation.CorrectionDivisor;
        var rows = new List<EffectDisplayRow>();
        foreach (EffectGroup group in EffectOrigins.Group(battle, actor, observedExSources))
        {
            var (name, valueKind) = Describe(group.Type);
            IReadOnlyList<EffectSnapshot> instances = group.Instances;
            bool canAdd = IsAdditive(valueKind) && instances.All(effect => !effect.Suppressed);
            bool showInSummary = canAdd && divisor > 0 && valueKind is (ValueKind.StatBonus or ValueKind.StatReduction);
            string origin = group.Type == 917 && actor.Awakening is { IsAwakened: true }
                ? $"固有条变身 · {actor.Unit.CharacterName}" : DescribeOrigin(group, battle);
            if (instances.Count == 1)
            {
                EffectSnapshot effect = instances[0];
                rows.Add(new EffectDisplayRow($"{name}  {FormatValue(effect, valueKind, battle, actor)}", $"{origin} · {Duration(effect, actor)}{SourceDescription(group, valueKind)}", showInSummary));
                continue;
            }

            string title = $"{name} · {instances.Count} 次施加";
            if (canAdd)
            {
                long total = instances.Sum(effect => RateValue(effect, valueKind));
                title += $" · 合计 {FormatRate(total, divisor, valueKind == ValueKind.Probability)}";
            }
            string detail = string.Join("\n", instances.Select(effect => $"{FormatValue(effect, valueKind, battle, actor)} · {Duration(effect, actor)}"));
            rows.Add(new EffectDisplayRow(title, $"{origin}\n{detail}{SourceDescription(group, valueKind)}", showInSummary));
        }
        foreach (EffectSnapshot effect in actor.QueuedEffects)
        {
            var (name, _) = Describe(effect.Type);
            rows.Add(new EffectDisplayRow($"{name}  待触发", $"待行动触发 · {Duration(effect)}"));
        }
        if (actor.PresentNotes is { Count: > 0 } presents)
        {
            string detail = string.Join("\n", presents.Select(present =>
            {
                string state = present.IsReserved ? "待触发" : "生效中";
                string caster = present.CasterLane >= 0 ? $" · 来源第 {present.CasterLane + 1} 列" : "";
                return $"位置 {present.Position} · {state}{caster}";
            }));
            rows.Add(new EffectDisplayRow($"礼物音符 · {presents.Count} 项", detail));
        }
        TeamSnapshot? team = battle.Players.Contains(actor) ? battle.PlayerTeam
            : battle.Enemies.Contains(actor) ? battle.EnemyTeam : null;
        if (team?.Barrier is { } barrier)
        {
            string barrierValue = barrier.Type switch
            {
                318 or 354 => $"HP 屏障 · 剩余 {DamageNumber.Format(barrier.Value)}",
                308 => $"次数屏障 · 剩余 {barrier.Value} 次",
                395 or 2016 => $"反击屏障 · 剩余 {barrier.Value} 次",
                _ => $"队伍屏障 · 当前值 {barrier.Value}"
            };
            string detail = "当前生效 · 队伍共享";
            ActorSnapshot? source = battle.Players.Concat(battle.Enemies).FirstOrDefault(note =>
                note.Lane == barrier.SourceLane && note.Unit.Id == barrier.SourceUnitId);
            if (source is not null)
            {
                detail += $" · 关联角色 第 {source.Lane + 1} 位 {source.Unit.CharacterName}";
                string[] candidates = source.Unit.Skills.Concat(source.Unit.SpecificSkills)
                    .Concat(source.Unit.EquipmentSkills).Concat(source.Unit.EnemySkills)
                    .Where(skill => skill.Name.Length > 0 && skill.Effects.Any(effect => effect.Type == barrier.Type))
                    .Select(skill => skill.Name).Distinct().ToArray();
                if (candidates.Length > 0) detail += "\n来源候选 · " + string.Join(" / ", candidates);
            }
            if (barrier.CounterSkills is { Count: > 0 } skills)
            {
                string names = string.Join(" / ", skills.Where(skill => skill.Name.Length > 0).Select(skill => skill.Name));
                if (names.Length > 0) detail += "\n反击技能 · " + names;
            }
            rows.Add(new EffectDisplayRow(barrierValue, detail));
        }
        if (team?.WeakGauge is { } gauge)
        {
            string status = gauge.IsBreaking == true ? "击破结算中" : gauge.IsBroken ? "已击破" :
                gauge.IsWarning ? "警告中 · 挡住 HP 伤害" : "量表尚未开启";
            if (gauge.IsBreaking is null) status += " · 击破过渡待核对";
            if (team.WeakGaugeRaw is { Phases.Count: > 0 } phases && ReferenceEquals(team, battle.EnemyTeam))
            {
                var next = ClientWeakGauge.NextMove(team, battle.Turn + 1, battle.PlayerTeam.ActionCount);
                if (gauge.IsWarning && phases.Phases[0]?.SpecialTriggers.FirstOrDefault() is { } trigger)
                {
                    var boss = battle.Enemies.FirstOrDefault(n => n.Lane == gauge.BossLane);
                    var special = boss?.Unit.WeakGaugeSpecialSkills.FirstOrDefault(s => s.SpecialId == gauge.SpecialSkillId);
                    if (trigger.Type == 1)
                        status += next.SpecialDue ? "\n下次 CT 检查将发动 SP" :
                            $"\n距 SP 发动 {gauge.WarningLimit - gauge.WarningElapsedCt + 1} CT";
                    else if (trigger.Type == 2) status += $"\nSP 条件 · 我方行动 {trigger.Value}";
                    if (!string.IsNullOrEmpty(special?.Name)) status += $" · {special.Name}";
                    if (special != null && ClientWeakGauge.SpecialPacket(battle, special) is { } raw)
                    {
                        status += $"\nSP 基础伤害 {raw.Value:N0}";
                        if (raw.Pierces) status += " · 穿透屏障";
                    }
                }
                if (next.StartWarning) status += $"\n按当前状态，下次移动将出现 Weak · 上限 {next.Gauge!.Maximum:N0}";
                else if (next.Recovered) status += "\n下次 CT 检查结束 BREAK";
                else if (gauge.IsBroken) status += $"\nBREAK 计时 {gauge.BreakElapsedCt}/{gauge.RecoveryTime} CT";
                if ((gauge.IsWarning || phases.Phases.Count > 1) && gauge.MinimumHpAfterBreak is > 0) status += $"\n击破后 HP 下限 {gauge.MinimumHpAfterBreak:N0}";
                foreach (var phase in phases.Phases.Skip(1))
                    if (phase is { Maximum: > 0 })
                    {
                        status += $"\n后续 Weak · 上限 {phase.Maximum:N0}";
                        if (phase.Triggers?.FirstOrDefault()?.DecreaseConditionText is { Length: > 0 } hint)
                            status += $" · {PlainText(hint)}";
                    }
            }
            string description = PlainText(gauge.Detail).Trim();
            string value = gauge.IsBreaking == true ? "击破结算中" : gauge.IsBroken ? "已击破" :
                gauge.IsWarning ? $"{DamageNumber.Format(gauge.Value)} / {DamageNumber.Format(gauge.Maximum)}" :
                $"尚未开启 · 上限 {DamageNumber.Format(gauge.Maximum)}";
            rows.Add(new EffectDisplayRow($"Weak 护盾 · {value}",
                description.Length > 0 ? $"{status}\n{description}" : status));
        }
        return rows.ToArray();
    }

    private static readonly string[] ExGainEvents =
    {
        "普攻", "蓄力指令", "蓄力攻击", "联击攻击", "Rumble 攻击",
        "受到普攻", "受到 Rumble", "受到联击", "受到 EX"
    };

    internal static string[] BuildFieldDetails(BattleSnapshot battle, ActorSnapshot actor)
    {
        if (battle.FieldEffects is not { Count: > 0 } fields) return Array.Empty<string>();
        int divisor = battle.Calculation.CorrectionDivisor;
        int damageCutRow = -1;
        var details = new List<string>();
        foreach (FieldEffectSnapshot field in fields)
        {
            bool? applies = ClientFieldEffects.AppliesToActor(field, actor, isPlayer: true);
            if (applies == false) continue;
            string detail = FormatFieldDetail(field, applies.HasValue, divisor);
            // The damage calculation uses the last applicable type 8 rather than adding its values.
            if (field.Type == 8 && damageCutRow >= 0)
            {
                details[damageCutRow] = detail;
                continue;
            }
            if (field.Type == 8) damageCutRow = details.Count;
            details.Add(detail);
        }
        return details.ToArray();
    }

    private static string FormatFieldDetail(FieldEffectSnapshot field, bool confirmed, int divisor)
    {
        string name = string.IsNullOrWhiteSpace(field.Name) ? "场地效果" : PlainText(field.Name).Trim();
        string nativeDetail = PlainText(field.Detail).Trim();
        string condition = PlainText(field.ConditionText).Trim();
        string detail = field.Type switch
        {
            8 or 1004 when nativeDetail.Length > 0 => nativeDetail,
            8 when divisor > 0 && field.Values.Length > 0 => "造成伤害削减 " +
                ((decimal)field.Values[0] / divisor).ToString("0.##%", CultureInfo.InvariantCulture),
            1004 when divisor > 0 && field.Values.Length > 1 =>
                $"指定事件 EX 获取 {FormatRate(field.Values[0], divisor, false)} · {FormatExGainEvents(field.Values[1])}",
            _ => nativeDetail.Length == 0 ? "本场效果已生效，详细说明暂未取得" : nativeDetail
        };
        string applicability = confirmed ? "" : "适用条件待查\n";
        return $"{name}\n{applicability}{detail}{(condition.Length == 0 ? "" : "\n适用条件 " + condition)}";
    }

    private static string FormatExGainEvents(int mask)
    {
        int knownBits = (1 << ExGainEvents.Length) - 1;
        if (mask == 0 || (mask & ~knownBits) != 0) return "特殊回能条件（见技能说明）";
        return string.Join("、", ExGainEvents.Where((_, index) => (mask & (1 << index)) != 0));
    }

    internal static string PlainText(string text)
    {
        string lines = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        return WebUtility.HtmlDecode(Regex.Replace(lines, @"</?(?:color|size|b|i|u|align|font|voffset|line-height|mark|sub|sup)(?:[=\s][^>]*)?>", "", RegexOptions.IgnoreCase));
    }

    private enum ValueKind
    {
        Raw, SkillParameters, StatBonus, StatReduction, ReferenceAttack, Probability, SuperCharge,
        RawRate, ResolvedRate, Flat, RawPoints, ResolvedPoints, Mark, Resistance, ReturnNotes, ModeChange, Status, Domination, SubAttribute,
        HolyBell, HolyBellChange, Advantage, RushCritical, SubRace, Ct, Counters, Encouragement, AttributeCount, AttributeCut
    }

    private static (string Name, ValueKind Kind) Describe(int type)
    {
        switch (type)
        {
            case 755: return ("超蓄力", ValueKind.SuperCharge);
            case 717: return ("形态调整", ValueKind.ModeChange);
            case 761: return ("礼物音符", ValueKind.Status);
            case 762: return ("圣钟", ValueKind.HolyBell);
            case 763: return ("圣钟等级变动", ValueKind.HolyBellChange);
            case 302: case 388: return ("行动CT缩短", ValueKind.RawRate);
            case 319: return ("蓄力 CT 缩短", ValueKind.RawRate);
            case 375: return ("RUSH 单次增加量", ValueKind.RawPoints);
            case 303: return ("重量", ValueKind.RawRate);
            case 403: return ("重量", ValueKind.StatReduction);
            case 402: case 444: return ("行动CT延长", ValueKind.RawRate);
            case 334: return ("强制移动免疫", ValueKind.Status);
            case 345: return ("击退免疫", ValueKind.Status);
            case 346: return ("眩晕保护", ValueKind.Status);
            case 439: return ("神族承伤增加", ValueKind.RawRate);
            case 445: return ("百合花蕾", ValueKind.Status);
            case 355: return ("庇护", ValueKind.Status);
            case 356: return ("受击反击", ValueKind.Counters);
            case 359: return ("反击强化", ValueKind.Counters);
            case 377: return ("亚种族", ValueKind.SubRace);
            case 739: return ("治疗驱动", ValueKind.Status);
            case 917: return ("变身状态", ValueKind.Status);
            case 918: return ("属性计数 +1", ValueKind.Status);
            case 920: return ("首次行动 CT 缩短", ValueKind.Ct);
            case 1003: return ("眩晕时间缩短", ValueKind.Ct);
            case 2000: case 3003: return ("有利属性伤害倍率", ValueKind.RawRate);
            case 2019: case 2022: case 2023: case 2024: return ("有利属性伤害倍率", ValueKind.Advantage);
            case 2021: return ("RUSH 暴击伤害", ValueKind.RushCritical);
            case 3002: return ("对决伤害倍率", ValueKind.RawRate);
            case 3004: return ("对眩晕目标伤害倍率", ValueKind.RawRate);
            case 3012: return ("对决获胜 EX 获取增加", ValueKind.RawPoints);
            case 3016: return ("联击 EX 获取增加", ValueKind.RawPoints);
            case 30006: return ("神属性", ValueKind.Status);
            case 30011: return ("属性计数", ValueKind.AttributeCount);
            case 30013: case 30034: case 30059: return ("对眩晕目标伤害倍率", ValueKind.ResolvedRate);
            case 30014: return ("激励", ValueKind.Encouragement);
            case 30022: return ("反击诱发", ValueKind.Status);
            case 30040: return ("家族羁绊", ValueKind.Status);
            case 30061: return ("暴食盛宴", ValueKind.Status);
            case 322: case 327: case 390: case 394: return ("行动CT缩短", ValueKind.ResolvedRate);
            case 30002: return ("行动 CT 固定缩短", ValueKind.Flat);
            case 339: case 30046: return ("EX 上升增加", ValueKind.RawPoints);
            case 2012: return ("联击 EX 获取增加", ValueKind.RawRate);
            case 30005: return ("联击伤害增加", ValueKind.ResolvedRate);
            case 370: case 30019: case 30044: case 30053: return ("EX 上升增加", ValueKind.ResolvedPoints);
            case 433: return ("EX 上升减少", ValueKind.RawPoints);
            case 338: return ("EX 消耗减少", ValueKind.RawPoints);
            case 350: case 352: case 30028: case 30050: return ("EX 消耗减少", ValueKind.ResolvedPoints);
            case 330: case 30039: return ("EX 消耗减少", ValueKind.RawRate);
            case 351: case 353: return ("EX 消耗减少", ValueKind.ResolvedRate);
            case 431: return ("EX 消耗增加", ValueKind.RawRate);
            case 304: case 324: case 329: case 344: return ("承受伤害减少", ValueKind.ResolvedRate);
            case 413: return ("魅惑", ValueKind.Status);
            case 414: return ("增伤标记", ValueKind.Mark);
            case 416: return ("炎属性承伤增加", ValueKind.RawRate);
            case 425: return ("光属性承伤增加", ValueKind.RawRate);
            case 434: return ("雷属性承伤增加", ValueKind.RawRate);
            case 435: return ("打击承伤增加", ValueKind.RawRate);
            case 438: return ("制压 · 人族承伤", ValueKind.Domination);
            case 307: return ("伤害反射", ValueKind.RawRate);
            case 415: case 428: case 447: return ("承受伤害增加", ValueKind.ResolvedRate);
            case 909: return ("种族承伤削减", ValueKind.RawRate);
            case 919: return ("非合击单位伤害减免", ValueKind.RawRate);
            case 914: return ("单次伤害上限", ValueKind.Flat);
            case 915: return ("承伤修正", ValueKind.AttributeCut);
            case 404: case 410: case 411: case 419: case 420: case 421: case 422: case 426: case 441: case 449: return ("承受伤害增加", ValueKind.ResolvedRate);
            case 308: case 395: case 2016: return ("次数屏障", ValueKind.Status);
            case 318: case 354: return ("HP屏障", ValueKind.Status);
            case 309: return ("挑衅", ValueKind.Status);
            case 331: return ("隐身", ValueKind.Status);
            case 335: return ("蓄力", ValueKind.Status);
            case 367: return ("亚属性", ValueKind.SubAttribute);
            case 417: return ("强制弱点", ValueKind.Status);
            case 427: return ("通常移动反转", ValueKind.Status);
            case 443: return ("睡眠", ValueKind.Status);
            case 500: return ("中毒", ValueKind.Status);
            case 501: return ("麻痹", ValueKind.Status);
            case 502: return ("恐慌", ValueKind.Status);
            case 503: return ("萎缩", ValueKind.Status);
            case 504: return ("封印", ValueKind.Status);
            case 507: return ("灼伤", ValueKind.Status);
            case 508: return ("冻伤", ValueKind.Status);
            case 310: return ("全异常状态抗性", ValueKind.Resistance);
            case 311: return ("中毒抗性", ValueKind.Resistance);
            case 312: return ("麻痹抗性", ValueKind.Resistance);
            case 313: return ("恐慌抗性", ValueKind.Resistance);
            case 314: return ("萎缩抗性", ValueKind.Resistance);
            case 315: return ("封印抗性", ValueKind.Resistance);
            case 316: return ("灼伤抗性", ValueKind.Resistance);
            case 317: return ("冻伤抗性", ValueKind.Resistance);
            case 358: case 30018: return ("行动后回位调整", ValueKind.Status);
            case 376: return ("行动结束后返位", ValueKind.ReturnNotes);
            case 337: return ("来源 ATK 系数", ValueKind.ReferenceAttack);
            case 400: return ("ATK", ValueKind.StatReduction);
            case 401: return ("暴击率", ValueKind.StatReduction);
            case 900: return ("技能参数强化", ValueKind.SkillParameters);
            case 3005: return ("最短 CT 抽取概率", ValueKind.Probability);
            case 3006: return ("普攻额外 RUSH 概率", ValueKind.Probability);
        }

        string name = EffectCatalog.Name(type);
        if (type != 2021 && !name.Contains("Passive", StringComparison.Ordinal))
        {
            if (name.Contains("AtkUp", StringComparison.Ordinal)) return ("ATK", ValueKind.StatBonus);
            if (name.Contains("CrtUp", StringComparison.Ordinal)) return ("暴击率", ValueKind.StatBonus);
            if (name.Contains("CriticalDamageUp", StringComparison.Ordinal)) return ("暴击伤害", ValueKind.StatBonus);
        }
        return ("其他效果", ValueKind.Raw);
    }

    private static bool IsAdditive(ValueKind kind)
        => kind is ValueKind.StatBonus or ValueKind.StatReduction or ValueKind.Probability;

    private static long RateValue(EffectSnapshot effect, ValueKind kind) => kind switch
    {
        ValueKind.StatReduction => -(long)effect.Values[0],
        ValueKind.Probability => effect.Values[0],
        _ => effect.SkillEffectValue
    };

    private static string FormatValue(EffectSnapshot effect, ValueKind kind, BattleSnapshot battle, ActorSnapshot actor)
    {
        int divisor = battle.Calculation.CorrectionDivisor;
        return kind switch
        {
            ValueKind.Raw or ValueKind.SkillParameters => FallbackValue(kind),
            ValueKind.RawRate => FormatRate(effect.Values[0], divisor, false),
            ValueKind.ResolvedRate => FormatRate(effect.SkillEffectValue, divisor, false),
            ValueKind.Resistance => $"{effect.Values[0]:+0;-0;0} 阶",
            ValueKind.SubRace => RaceName(effect.Values[0]),
            ValueKind.Ct => $"{effect.Values[0]} CT",
            ValueKind.Counters => $"剩余 {effect.Values[0]} 次",
            ValueKind.Encouragement => $"联击 {effect.Values[0]} 人以上时，回位不超过 {effect.Values[1]} 格",
            ValueKind.AttributeCount => $"{effect.Values[0]:+0;-0;0}",
            ValueKind.Advantage or ValueKind.RushCritical => DynamicRate(battle, actor, effect),
            ValueKind.Flat => DamageNumber.Format(effect.Values[0]),
            ValueKind.RawPoints => $"{effect.Values[0]} 点",
            ValueKind.ResolvedPoints => $"{effect.SkillEffectValue} 点",
            ValueKind.Mark => $"{FormatRate(effect.Values[0], divisor, false)} · 普攻扣晕 ×{effect.Values[1]}",
            ValueKind.ReturnNotes => $"{Math.Clamp(effect.Values[0], 1, 30)} 格",
            ValueKind.ModeChange => $"基础 ATK {FormatRate(effect.Values[0], divisor, false)} · " +
                $"EX 上升 {FormatRate(effect.Values[1], divisor, false)} · 行动 CT {effect.Values[2]:+0;-0;0}",
            ValueKind.Status => "生效中",
            ValueKind.HolyBell => actor.HolyBell is { Enabled: true } bell ? $"Lv.{bell.Level}/{bell.Maximum}"
                : effect.Values.Length >= 2 && effect.Values[1] > 0 ? $"Lv.{effect.Values[0]}/{effect.Values[1]}" : "生效中",
            ValueKind.HolyBellChange => effect.Values.Length >= 2 && effect.Values[1] != 0
                ? $"{(effect.Values[0] == 1 ? effect.Values[1] : -effect.Values[1]):+0;-0;0}" : "生效中",
            ValueKind.SubAttribute => AttributeName(effect.Values.ElementAtOrDefault(0)),
            ValueKind.AttributeCut => $"{(effect.Values[2] == 2 ? "非" : "")}{AttributeName(effect.Values[1])}属性攻击 " +
                FormatRate(-(long)effect.Values[0], divisor, false),
            ValueKind.Domination => FormatDomination(effect, actor.DominationLevel, divisor),
            ValueKind.SuperCharge when divisor > 0 => "基础 ATK ×" + ((10000m + effect.Values[0]) / divisor).ToString("0.##", CultureInfo.InvariantCulture),
            ValueKind.SuperCharge => FallbackValue(kind),
            _ => FormatRate(RateValue(effect, kind), divisor, kind == ValueKind.Probability)
        };
    }

    private static string DynamicRate(BattleSnapshot battle, ActorSnapshot actor, EffectSnapshot effect)
    {
        var team = battle.Players.Contains(actor) ? battle.PlayerTeam : battle.EnemyTeam;
        int divisor = battle.Calculation.CorrectionDivisor;
        var v = effect.Values;
        int rate;
        if (effect.Type == 2021)
            rate = ClientStatFormula.RushCriticalRate(effect, team.Rush);
        else if (!ClientAttributeFormula.TryGetAdvantageRate(battle, team, effect, team.Rush, out rate, out var issue))
            return issue;
        string basis = effect.Type switch
        {
            2019 or 2021 => $"RUSH {team.Rush}，每点 {FormatRate(v[1], divisor, false)}，上限 {FormatRate(v[2], divisor, false)}",
            2022 => $"每种主属性 {FormatRate(v[0], divisor, false)}",
            2023 => $"每名符合属性或种族的队友 {FormatRate(v[0], divisor, false)}",
            _ => $"每次追加发动 {FormatRate(v[1], divisor, false)}"
        };
        return $"{FormatRate(rate, divisor, false)}（{basis}）";
    }

    private static string FormatDomination(EffectSnapshot effect, int? observedLevel, int divisor)
    {
        if (observedLevel is not int observed || effect.Values.Length < 2)
            return "数值待取得";

        int level = Math.Max(1, observed);
        long rate = effect.Values[0] + (level - 1L) * effect.Values[1];
        return $"{FormatRate(rate, divisor, false)}（{level}层）";
    }

    private static string FormatRate(long value, int divisor, bool probability)
    {
        if (divisor <= 0)
            return "数值待取得";

        if (probability)
            value = Math.Clamp(value, 0, divisor);
        string format = probability ? "0.##" : "+0.##;-0.##;0";
        return (value * 100m / divisor).ToString(format, CultureInfo.InvariantCulture) + "%";
    }

    private static string FallbackValue(ValueKind kind)
        => kind == ValueKind.SkillParameters ? "已计入对应技能" : "生效中";

    private static string SourceDescription(EffectGroup group, ValueKind kind)
    {
        // Enchant descriptions contain a literal zero placeholder. The row uses the rolled value.
        if (group.Type is 3002 or 3003 or 3004 or 3005 or 3006 or 3012 or 3016) return "";
        if (kind is not (ValueKind.Raw or ValueKind.SkillParameters or ValueKind.Status or ValueKind.HolyBell or ValueKind.HolyBellChange
            or ValueKind.Advantage or ValueKind.RushCritical or ValueKind.Counters) &&
            group.Instances.All(effect => effect.Apply <= 0 && effect.Trigger <= 0))
            return "";
        string[] descriptions = group.Candidates.Select(candidate => PlainText(candidate.Skill.Description).Trim())
            .Where(text => text.Length > 0).Distinct().ToArray();
        return descriptions.Length == 0 ? "" : "\n技能说明\n" + string.Join("\n", descriptions);
    }

    private static string DescribeOrigin(EffectGroup group, BattleSnapshot battle)
    {
        if (group.Origin is not null) return DescribeOrigin(group.Origin);
        if (group.Candidates.Count > 0)
            return "来源候选 · " + string.Join(" / ", group.Candidates.Select(DescribeOrigin).Distinct());
        EffectSnapshot effect = group.Instances[0];
        string? source = battle.Players.Concat(battle.Enemies)
            .FirstOrDefault(actor => actor.Unit.Id == effect.SourceUnitId && actor.Lane == effect.SourceLane)?.Unit.CharacterName;
        string prefix = string.IsNullOrEmpty(source) ? "" : $"关联角色 {source} · ";
        return prefix + (effect.IsCopy ? "复制效果，原始技能未保留" : "技能来源尚未唯一确认");
    }
    private static string DescribeOrigin(EffectOrigin? origin)
    {
        if (origin is null)
            return "来源未定";

        string unitName = origin.Unit.CharacterName;
        if (string.IsNullOrEmpty(unitName))
            unitName = string.IsNullOrEmpty(origin.Unit.UnitName) ? "单位名称未取得" : origin.Unit.UnitName;
        string skill = string.IsNullOrEmpty(origin.Skill.Name) ? "技能名称未取得" : origin.Skill.Name;
        if (origin.Kind is EffectOriginKind.SisterActive or EffectOriginKind.SisterSupport)
            unitName = $"Sister {unitName}";
        return $"{unitName} · {skill}";
    }

    private static string AttributeName(int value) => value switch
    {
        1 => "炎", 2 => "水", 3 => "雷", 4 => "光", 5 => "闇",
        _ => "属性待取得"
    };

    internal static string RaceName(int race) => race switch
    {
        1 => "人族",
        2 => "神族",
        3 => "魔族",
        _ => "指定种族"
    };

    private static string Duration(EffectSnapshot effect, ActorSnapshot? owner = null)
    {
        string time = effect.Type == 376 && effect.Time >= 0
            ? $"剩余 {effect.Time} 次"
            : (effect.TimeType, effect.Time) switch
            {
                (_, < 0) => "持续条件以技能说明为准",
                // CheckExecute(18) compares the owning Note's CT with TriggerValue1.
                // The registered counter can run for 9999 CT even when that window is 60 CT.
                (0, _) when owner != null && effect is { Trigger: 18, Target: 1, TriggerValues.Length: > 0 } =>
                    $"剩余 {Math.Min(effect.Time, Math.Max(0, effect.TriggerValues[0] - owner.Ct))} CT",
                (0, > 0) when effect.TimeMaximum == 9999 && effect.Trigger != 0 => "条件生效中",
                (0, > 0) when effect.TimeMaximum == 9999 && effect.Values.ElementAtOrDefault(3) == 2 => "持续生效",
                (0, _) => $"剩余 {effect.Time} CT",
                (1, _) => $"受效角色再行动 {effect.Time} 次",
                (2, _) => $"来源角色再行动 {effect.Time} 次",
                (3, _) => $"受效角色再行动 {effect.Time} 次（时间线限制）",
                (4, _) => $"蓄力选择 {effect.Time} 次",
                (5, _) => $"触发 {effect.Time} 次",
                _ => "持续条件以技能说明为准"
            };
        string condition = effect switch
        {
            { Type: 909, Values.Length: >= 5 } => effect.Values[1] == 0 ? " · 全种族" :
                $" · {(effect.Values[2] == 1 ? "" : "排除")}{RaceName(effect.Values[1])}" +
                (effect.Values[4] != 0 ? "（含亚种族）" : ""),
            { Type: 410, Values.Length: >= 4 } when effect.Values[1] == 2 && effect.Values[3] == 1 =>
                $" · 按己方{RaceName(effect.Values[2])}人数",
            _ => ""
        };
        return time + condition + (effect.Suppressed ? " · 受抑制" : "");
    }
}



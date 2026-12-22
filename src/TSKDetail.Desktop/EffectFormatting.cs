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
            string origin = DescribeOrigin(group, battle);
            if (instances.Count == 1)
            {
                EffectSnapshot effect = instances[0];
                rows.Add(new EffectDisplayRow($"{name}  {FormatValue(effect, valueKind, divisor, actor.DominationLevel)}", $"{origin} · {Duration(effect)}{SourceDescription(group, valueKind)}", showInSummary));
                continue;
            }

            string title = $"{name} · {instances.Count} 次施加";
            if (canAdd)
            {
                long total = instances.Sum(effect => RateValue(effect, valueKind));
                title += $" · 合计 {FormatRate(total, divisor, valueKind == ValueKind.Probability)}";
            }
            string detail = string.Join("\n", instances.Select(effect => $"{FormatValue(effect, valueKind, divisor, actor.DominationLevel)} · {Duration(effect)}"));
            rows.Add(new EffectDisplayRow(title, $"{origin}\n{detail}{SourceDescription(group, valueKind)}", showInSummary));
        }
        foreach (EffectSnapshot effect in actor.QueuedEffects)
        {
            var (name, _) = Describe(effect.Type);
            rows.Add(new EffectDisplayRow($"{name}  待触发", $"待行动触发 · {Duration(effect)}"));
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
                gauge.IsWarning ? "警告中 · 挡住 HP 伤害" : "量表已加载";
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
            string value = $"{DamageNumber.Format(gauge.Value)} / {DamageNumber.Format(gauge.Maximum)}";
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
        RawRate, ResolvedRate, Flat, RawPoints, ResolvedPoints, Mark, Resistance, ReturnNotes, ModeChange, Status, Domination, SubAttribute
    }

    private static (string Name, ValueKind Kind) Describe(int type)
    {
        switch (type)
        {
            case 755: return ("超蓄力", ValueKind.SuperCharge);
            case 717: return ("形态调整", ValueKind.ModeChange);
            case 302: case 388: return ("行动CT缩短", ValueKind.RawRate);
            case 319: return ("蓄力 CT 缩短", ValueKind.RawRate);
            case 375: return ("RUSH 单次增加量", ValueKind.RawPoints);
            case 303: return ("重量", ValueKind.RawRate);
            case 403: return ("重量", ValueKind.StatReduction);
            case 402: case 444: return ("行动CT延长", ValueKind.RawRate);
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
            case 909: return ("种族承伤削减", ValueKind.RawRate);
            case 919: return ("非合击单位伤害减免", ValueKind.RawRate);
            case 914: return ("单次伤害上限", ValueKind.Flat);
            case 404: case 410: case 411: case 419: case 420: case 421: case 422: case 426: case 441: return ("承受伤害增加", ValueKind.ResolvedRate);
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

    private static string FormatValue(EffectSnapshot effect, ValueKind kind, int divisor, int? dominationLevel)
        => kind switch
        {
            ValueKind.Raw or ValueKind.SkillParameters => FallbackValue(kind),
            ValueKind.RawRate => FormatRate(effect.Values[0], divisor, false),
            ValueKind.ResolvedRate => FormatRate(effect.SkillEffectValue, divisor, false),
            ValueKind.Resistance => FormatRate(effect.Values[0], divisor, true),
            ValueKind.Flat => DamageNumber.Format(effect.Values[0]),
            ValueKind.RawPoints => $"{effect.Values[0]} 点",
            ValueKind.ResolvedPoints => $"{effect.SkillEffectValue} 点",
            ValueKind.Mark => $"{FormatRate(effect.Values[0], divisor, false)} · 普攻扣晕 ×{effect.Values[1]}",
            ValueKind.ReturnNotes => $"{Math.Clamp(effect.Values[0], 1, 30)} 格",
            ValueKind.ModeChange => $"基础 ATK {FormatRate(effect.Values[0], divisor, false)} · " +
                $"EX 上升 {FormatRate(effect.Values[1], divisor, false)} · 行动 CT {effect.Values[2]:+0;-0;0}",
            ValueKind.Status => "生效中",
            ValueKind.SubAttribute => effect.Values.ElementAtOrDefault(0) switch
            {
                1 => "炎", 2 => "水", 3 => "雷", 4 => "光", 5 => "闇",
                _ => "属性待取得"
            },
            ValueKind.Domination => FormatDomination(effect, dominationLevel, divisor),
            ValueKind.SuperCharge when divisor > 0 => "基础 ATK ×" + ((10000m + effect.Values[0]) / divisor).ToString("0.##", CultureInfo.InvariantCulture),
            ValueKind.SuperCharge => FallbackValue(kind),
            _ => FormatRate(RateValue(effect, kind), divisor, kind == ValueKind.Probability)
        };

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
        if (kind is not (ValueKind.Raw or ValueKind.SkillParameters or ValueKind.Status) &&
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

    internal static string RaceName(int race) => race switch
    {
        1 => "人族",
        2 => "神族",
        3 => "魔族",
        _ => "指定种族"
    };

    private static string Duration(EffectSnapshot effect)
    {
        string time = effect.Type == 376 && effect.Time >= 0
            ? $"剩余 {effect.Time} 次"
            : (effect.TimeType, effect.Time) switch
            {
                (_, < 0) => "持续条件以技能说明为准",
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



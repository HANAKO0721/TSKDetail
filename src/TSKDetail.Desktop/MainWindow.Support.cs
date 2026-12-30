using TSKDetail.Core;

namespace TSKDetail.Desktop;

public partial class MainWindow
{
    // Never combine across an intervening effect or another member's turn.
    private static IEnumerable<string> StackLabels(IReadOnlyList<string> labels)
    {
        for (int start = 0, end; start < labels.Count; start = end)
        {
            end = start + 1;
            while (end < labels.Count && labels[end] == labels[start]) end++;
            yield return end == start + 1 ? labels[start] : $"{labels[start]} ×{end - start}";
        }
    }

    private static ForecastRow SupportRow(ComputedBattleView view, int slot, SkillSnapshot skill,
        string immediateRush, string allyCounter, long? selfHpDamage = null)
    {
        string label = SkillLabel(slot, skill);
        string description = EffectFormatting.PlainText(skill.Description).Trim();
        var effects = new List<string>();
        var conditional = new List<string>();
        // After a cast the live panel shows the new stats. Its effect description
        // still belongs to the EX and skill-use counts at the time of selection.
        var b = view.Forecast!.Input;
        int divisor = b.Calculation.CorrectionDivisor;
        if (selfHpDamage is long cost) effects.Add(FormatSelfHpDebit(cost));
        if (view.Forecast is { Actor: var actor, Target: { } enemy } && view.Panel is { } panel)
        {
            int[] order = b.Command.ArrivalLanes is { Count: > 0 } lanes ? lanes.ToArray() : new[] { actor.Lane };
            var projection = new ClientActionPrediction.Projection(b, order, enemy.Lane, EffectCatalog.Names);
            foreach (var (e, value, recipients) in projection.SupportEffects(actor, panel.BaseAttack, skill, slot, b.Scene != 9))
            {
                if (e.Type is >= 100 and < 200 || e.Values.Length == 0) continue;
                string text = SupportLabel(e, value, divisor);
                if (text.Length == 0) continue;
                string scope = e.Type switch
                {
                    >= 601 and <= 614 or 308 or 318 or 354 => "我方",
                    356 or 359 or 395 or 2016 => "",
                    _ => e.Target switch
                    {
                        1 => "自身", 2 => $"敌方第 {enemy.Lane + 1} 列", 4 => "敌全体",
                        13 => "行动 CT 最慢的队友", 21 => "目标及相邻", 27 => "目标及左右两列",
                        100 => "同目标", 300 or 63 => "联击成员",
                        _ when recipients?.Length == b.Players.Count => "全队",
                        _ when recipients is { Length: > 0 } => $"我方第 {string.Join("、", recipients)} 列",
                        3 => "全队", 25 => "最后方", 26 => "眩晕队友",
                        30 => "左邻", 34 => "右邻", 35 => "右侧两列", 36 => "右侧三列", 37 => "右侧四列",
                        10 => "当前 ATK 最高的队友",
                        47 => AttributeLabel(e.TargetValues[0]) + "属性队友",
                        48 => EffectFormatting.RaceName(e.TargetValues[0]) + "队友", _ => "指定目标"
                    }
                };
                string duration = e.TimeType switch
                {
                    0 when e.Time is > 0 and < 9999 => $"（{e.Time} CT）",
                    1 when e.Time is > 0 and < 9999 => $"（{e.Time} 次行动）",
                    5 when e.Time is > 0 and < 9999 => $"（{e.Time} 次 EX）",
                    _ => ""
                };
                string line = (scope.Length == 0 ? "" : scope + " ") + text + duration;
                if (recipients is { Length: 0 }) conditional.Add($"未满足条件 · {line}");
                else if (e.Apply != 0 && recipients == null) conditional.Add($"条件效果 · {line}");
                else effects.Add(line);
            }
        }
        effects.AddRange(conditional);
        var lines = StackLabels(effects).ToArray();
        if (lines.Length == 0) lines = new[] { description.Length > 0 ? description : skill.Name };
        string brief = string.Join("  ·  ", lines.Take(3)) + (lines.Length > 3 ? $"  +{lines.Length - 3} 项" : "");
        string detail = $"{label} · {skill.Name}{immediateRush}\n" + string.Join("\n", lines);
        if (description.Length > 0 && !lines.Contains(description)) detail += "\n\n" + description;
        return new ForecastRow(label, "技能效果", "", "", "", lines[0], detail + allyCounter, Effects: brief);
    }

    private static string AttributeLabel(int value) => value switch
    {
        1 => "火", 2 => "水", 3 => "雷", 4 => "光", 5 => "暗", _ => "指定"
    };

    private static string SupportLabel(SkillEffectDefinition effect, int? value, int fraction)
    {
        int[] v = effect.Values;
        string Movement() => v.Length > 1 && v[1] > v[0] ? $"{v[0]}～{v[1]} 格" : $"{v[0]} 格";
        string Rate(string name) => value.HasValue ? $"{name}{Percent(value.Value, fraction)}" : name.TrimEnd('+', '−');
        return effect.Type switch
        {
            200 or 201 => "击退 " + Movement(), 202 => "位置转移",
            300 or 320 or 325 or 340 or 349 or 362 or 363 or 371 or 380 or 391 or 30023 or 30037 or 30038 or 30041 => Rate("ATK +"),
            301 or 321 or 326 or 341 or 365 or 372 or 399 => Rate("暴击率 +"),
            357 or 366 or 374 or 398 or 30000 or 30001 or 30010 or 30017 or 30042 or 30060 => Rate("暴伤 +"),
            302 or 327 or 390 => Rate("行动 CT −"), 303 => Rate("重量 +"), 304 => Rate("承伤 −"),
            307 => Rate("反伤 "), 308 or 395 or 2016 => $"屏障 {v[0]} 次",
            309 => "挑衅", 310 => $"全异常抗性 +{v[0]} 阶", 316 => $"灼伤抗性 +{v[0]} 阶",
            318 => $"HP 屏障 {Percent(v[0], fraction)}", 324 => Rate("承伤 −"), 331 => "隐身",
            335 => "蓄力", 755 => "超蓄力", 337 => $"追加施放者基础 ATK ×{v[0] / (double)fraction:0.##}",
            338 or 350 or 352 or 30028 or 30050 => value.HasValue ? $"EX 消耗 −{value}" : "减少 EX 消耗", 339 => $"EX 上升 +{v[0]}",
            351 or 353 => Rate("EX 消耗 −"), 354 => $"HP 屏障 {v[0]:N0}", 355 => "庇护",
            356 => "准备反击 · 推进", 359 => "准备反击 · 增攻",
            358 when v[0] == 1 => "回位至前方第 2 位队友处", 358 => "调整回位",
            345 => "免疫击退", 367 => value is > 0 ? $"赋予{AttributeLabel(value.Value)}亚属性" : "赋予亚属性",
            375 => $"普攻及技能 RUSH 增量 ×{v[0]}",
            376 => $"回位 {v[0]} 格", 381 => Rate("ATK +"), 382 => Rate("暴伤 +"),
            400 => Rate("ATK −"), 402 => Rate("行动 CT +"), 403 => Rate("重量 −"),
            404 or 410 or 420 or 428 or 432 or 447 or 449 => Rate("承伤 +"),
            405 when v.Length > 1 => $"强制眩晕 {v[1]} CT", 413 => "魅惑", 427 => "移动反转",
            500 => "中毒", 501 => "麻痹", 502 => "恐慌", 503 => "萎缩",
            504 => "封印", 507 => "灼伤", 508 => "冻伤",
            601 or 605 or 607 or 608 or 610 or 612 or 613 or 614 => Rate("HP 回复 "),
            602 or 611 when value.HasValue => $"每 CT 回复 HP {Percent(value.Value, fraction)}",
            602 or 609 or 611 => "持续回复 HP", 603 => "解除眩晕", 604 => $"眩晕值恢复 {v[0]}",
            606 => $"解除眩晕并恢复眩晕值 {v[0]}", 700 => "解除减益及异常", 701 => "解除增益",
            728 => $"每解除 1 项减益或异常回复 {v[0]} EX，最多 {v[1]}",
            726 when value.HasValue => $"吸取至多 {value} EX，返还 {Percent(v[3], fraction)}",
            702 or 712 or 730 or 745 when v.Length > 1 && value.HasValue => $"吸取至多 {value} EX，返还 {Percent(v[1], fraction)}",
            704 => "解除屏障", 705 => "前移 " + Movement(),
            706 when v[0] == 1 => "移至前方第 2 位队友处", 706 => "调整前后位置",
            702 or 712 or 726 or 730 or 745 => "吸取 EX", 716 => "解除自身状态", 717 => "切换形态",
            719 => $"固有量表 +{v[0]}", 750 => "移动已设置的共享爱心炸弹", 761 => "设置礼物音符",
            762 => v.Length >= 2 && v[1] > 0 ? $"圣钟 Lv.{v[0]}/{v[1]}" : "赋予圣钟",
            763 => v.Length >= 2 && v[1] != 0 ? $"圣钟等级 {(v[0] == 1 ? v[1] : -v[1]):+0;-0;0}" : "圣钟等级变动",
            764 => $"墨染区域扩大 {v[0]} 格", 765 => "墨染等级", 766 => "练气",
            767 => $"练气 {value:+0;-0;0}", 6001 => "展开墨染区域",
            30022 => "诱发反击", 30040 => "羁绊效果",
            _ => ""
        };
    }
}

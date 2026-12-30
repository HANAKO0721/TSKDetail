using System.Globalization;
using System.Text.Json;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

public partial class MainWindow
{
    private UnisonDisplay? currentGroup;
    private UnisonPlan? previousPlan;
    private int? lastFocused;
    private int lastRecordedSlot;
    private readonly Dictionary<int, ImageSource> portraits = new();
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal);

    // Optional, installed translation data. Never rewrite the reader's identifiers or raw skill text.
    internal static void LoadNames(string gamePath)
    {
        string file = System.IO.Path.Combine(gamePath, "BepInEx", "plugins", "TSKHook.UI", "offline-dictionary.json");
        if (!File.Exists(file)) return;
        try
        {
            using var input = File.OpenRead(file);
            using var doc = JsonDocument.Parse(input);
            if (!doc.RootElement.TryGetProperty("ui", out var map) || map.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in map.EnumerateObject())
                if (entry.Name.Length <= 60 && entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 } value)
                    Names[entry.Name] = value;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Diagnostics.Write("name-dictionary", e.Message);
        }
    }

    internal void ApplyPortraits(TimelineFrame data)
    {
        const int size = TimelineFrame.PortraitSize;
        portraits.Clear();
        foreach (var (unit, bgra) in data.Portraits!)
        {
            var image = System.Windows.Media.Imaging.BitmapSource.Create(size, size, 96, 96,
                PixelFormats.Bgra32, null, bgra, size * 4);
            image.Freeze();
            portraits.Add(unit, image);
        }
        if (currentGroup?.Key.Battle == data.BattleInstance) ShowFace(currentGroup.Selected);
        if (currentGroup?.Key.Battle == data.BattleInstance && QueueRows.ItemsSource is QueueRow[] rows)
        {
            var updated = rows.Select(r => r with
            {
                Portrait = portraits.GetValueOrDefault(currentGroup.Members.First(m => m.Lane == r.Lane).Actor.Unit.Id)
            }).ToArray();
            if (!rows.SequenceEqual(updated)) QueueRows.ItemsSource = updated;
        }
    }

    private void ShowFace(MemberStep step)
    {
        bool visible = portraits.TryGetValue(step.Actor.Unit.Id, out var face);
        FocusPortrait.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        FocusPortrait.Fill = visible ? new ImageBrush(face) : null;
    }

    private static string Local(string text) => Names.GetValueOrDefault(text, text);

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _updating) return;
        bool preview = PreviewTab.IsChecked == true;
        RequestSelection(!preview, preview, null);
    }

    private void InspectMember(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: QueueRow row } || currentGroup == null) return;
        var plan = ActivePlan() with { Inspect = row.Lane };
        if (currentGroup.IsLive)
            RequestSelection(false, false, plan);
        else RequestPlan(plan, false);
    }

    private void ChooseForecast(object sender, RoutedEventArgs e)
    {
        if (currentGroup is not { Preview: true, IsLive: false } g) return;
        int slot = sender == NormalForecast ? 0 : sender == Ex1Forecast ? 1 : 2;
        if (slot == 1 && g.Selected.View.Ex1 == null || slot == 2 && g.Selected.View.Ex2 == null) return;
        if (slot != g.Selected.Slot) RequestPlan(ActivePlan().Choose(g.Focus, slot), true);
    }

    private void PlanAction(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QueueRow row, Tag: string slot } && currentGroup is { IsLive: false })
            RequestPlan(ActivePlan().Choose(row.Lane, int.Parse(slot, CultureInfo.InvariantCulture)), true);
    }

    private UnisonPlan ActivePlan() => RequestedSelection.Plan is { } plan && plan.Key == currentGroup!.Key
        ? plan : UnisonPlan.Empty(currentGroup!.Key);

    private void RequestPlan(UnisonPlan plan, bool undo)
    {
        if (undo) previousPlan = ActivePlan();
        RequestSelection(false, true, plan);
    }

    private void ToggleGauge(object sender, RoutedEventArgs e)
    {
        var plan = ActivePlan();
        RequestPlan(plan with { HighGauge = !plan.HighGauge }, true);
    }

    private void ToggleShield(object sender, RoutedEventArgs e)
    {
        var group = currentGroup!;
        int index = group.BreakAt is { } active ? group.ShieldBreaks.ToList().IndexOf(active) + 1 : 0;
        (int Lane, int Slot)? choice = index < group.ShieldBreaks.Count ? group.ShieldBreaks[index] : null;
        RequestPlan(ActivePlan() with { BreakAt = choice }, true);
    }

    private void ToggleStun(object sender, RoutedEventArgs e)
    {
        var plan = ActivePlan();
        RequestPlan(plan with { StunChoice = (plan.StunChoice + 1) % currentGroup!.StunChoices }, true);
    }

    private void ToggleStatus(object sender, RoutedEventArgs e)
    {
        var plan = ActivePlan();
        RequestPlan(plan with { StatusHit = !plan.StatusHit }, true);
    }

    private void SelectCriticalWindow(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || currentGroup is not { Preview: true, IsLive: false } group || CriticalChoice.SelectedIndex < 0) return;
        (int Lane, int Hit)? pick = CriticalChoice.SelectedIndex == 0 ? null : group.CriticalWindows[CriticalChoice.SelectedIndex - 1];
        if (pick != group.FirstCritical)
            RequestPlan(ActivePlan() with { FirstCritical = pick, Inspect = pick?.Lane ?? group.Focus }, true);
    }

    private void TogglePath(object sender, RoutedEventArgs e)
    {
        var group = currentGroup!;
        RequestPlan(ActivePlan() with
        {
            BonusLanes = group.AllBonusesSelected ? Array.Empty<int>() : group.Members.Select(m => m.Lane).ToArray()
        }, true);
    }

    private void ToggleMemberRush(object sender, RoutedEventArgs e)
    {
        var row = (QueueRow)((Button)sender).DataContext;
        RequestPlan(ActivePlan().ToggleBonus(row.Lane), true);
    }

    private void UndoChoice(object sender, RoutedEventArgs e)
    {
        if (previousPlan?.Key != currentGroup?.Key || previousPlan == null) return;
        RequestPlan(previousPlan, false);
        previousPlan = null;
    }

    private void ResetChoices(object sender, RoutedEventArgs e)
    {
        if (currentGroup != null) RequestPlan(UnisonPlan.Empty(currentGroup.Key), true);
    }

    private sealed record HitCell(string Title, string Value);

    private sealed record QueueRow(int Lane, string Order, string Name, string FullName, Brush Color, ImageSource? Portrait,
        bool Selected, bool Confirmed, bool Conflict, bool ShowChoices, int Slot, string Slot1, string Slot2,
        bool Can1, bool Can2, string Cost1, string Cost2, string Ex, string Rush, string Ratio, string Damage,
        string Action, string Status, string RangeNote, bool CanToggleBonus, bool BonusSelected)
    {
        public Visibility BonusButton => CanToggleBonus ? Visibility.Visible : Visibility.Collapsed;
        public string BonusMark => BonusSelected ? "+1" : "+0";
        public string Monogram => Name.Length > 0 ? Name[..1] : (Lane + 1).ToString();
        public Visibility Buttons => ShowChoices ? Visibility.Visible : Visibility.Collapsed;
        public Visibility Caption => ShowChoices ? Visibility.Collapsed : Visibility.Visible;
        public Brush Fill0 => Fill(0);
        public Brush Fill1 => Fill(1);
        public Brush Fill2 => Fill(2);
        public Brush Ink0 => Ink(0);
        public Brush Ink1 => Ink(1);
        public Brush Ink2 => Ink(2);
        private Brush Fill(int i) => Slot == i ? Conflict ? Brushes.IndianRed : Brushes.RoyalBlue : Brushes.Transparent;
        private Brush Ink(int i) => Slot == i ? Brushes.White : (Brush)Application.Current.FindResource("PanelAccent");
    }

    private static readonly Brush[] Emblems = { Brushes.SlateBlue, Brushes.IndianRed, Brushes.SteelBlue,
        Brushes.DarkGoldenrod, Brushes.MediumPurple, Brushes.DarkSlateBlue, Brushes.DarkCyan };
    private static string GroupNumber(double? value) => value switch
    {
        null => "—",
        >= 100_000_000 => $"{value / 100_000_000:0.##} 亿",
        >= 100_000 => $"{value / 10_000:0.##} 万",
        _ => value.Value.ToString("N0", CultureInfo.InvariantCulture)
    };

    private static string Measured(long? amount) => amount is >= 0 and < 100_000_000
        ? amount.Value.ToString("N0", CultureInfo.InvariantCulture) : GroupNumber(amount);

    private void RenderResources(ComputedBattleView view)
    {
        var b = view.Snapshot;
        var team = b.PlayerTeam;
        var actor = b.Players.ElementAtOrDefault(view.ActorIndex);
        bool personal = view.IsDefeatAttack && actor?.NoteBattleMode == 5 && actor.MaxHp > 0;
        long hp = personal ? actor!.Hp : team.Hp, max = personal ? actor!.MaxHp : team.MaxHp;
        ResourceHpLabel.Text = personal ? "个人 HP" : "队伍 HP";
        ResourceHp.Text = hp.ToString("N0", CultureInfo.InvariantCulture);
        ResourceHp.ToolTip = $"{hp:N0} / {max:N0}" + (hp > max ? $" · 过量 {hp-max:N0}" : "");
        ResourceEx.Text = $"{team.EffectiveEx} / {team.MaxEx}";
        ResourceEx.ToolTip = $"主条 {team.Ex} · 技能副条 {team.SkillSubEx} · 场地副条 {team.FieldSubEx}";
        ResourceRush.Text = $"{team.Rush}  ×{BaseMultiplier(b, team.Rush):0.##}";
        ((ScaleTransform)HpBar.RenderTransform).ScaleX = max > 0 ? Math.Clamp((double)hp / max, 0, 1) : 0;
        ((ScaleTransform)ExBar.RenderTransform).ScaleX = team.MaxEx > 0 ? Math.Clamp((double)team.Ex / team.MaxEx, 0, 1) : 0;
    }

    private static float BaseMultiplier(BattleSnapshot b, int rush) => ClientStatFormula.CalculateRushMultiplier(rush,
        b.Calculation.RushBaseRate, b.Calculation.RushCorrections, 0, 0, b.Calculation.CorrectionDivisor);

    private void ResetGroup()
    {
        currentGroup = null;
        previousPlan = null;
        lastFocused = null;
        QueueRows.ItemsSource = null;
        GroupTitle.Text = "UNISON";
        FocusPanel.Visibility = UnisonPanel.Visibility = PlanNotice.Visibility = Visibility.Collapsed;
        StunChoice.Visibility = ShieldChoice.Visibility = StatusChoice.Visibility = GaugeChoice.Visibility = PathChoice.Visibility = ResetPlan.Visibility = Visibility.Collapsed;
        CharacterChoice.IsEnabled = TargetChoice.IsEnabled = true;
    }

    private void RenderUnison(ComputedBattleView view)
    {
        RenderResources(view);
        bool compact = view.Group is { IsLive: true, Preview: false } or { Members.Count: >= 5 };
        Grid.SetRow(CombatStats, compact ? 0 : 1);
        Grid.SetRow(ForecastGrid, compact ? 1 : 0);
        if (view.Group is not { } g)
        {
            ResetGroup();
            GroupTitle.Text = view.Snapshot.AttackTeam == 0 ? "ACT" : "敌方";
            return;
        }
        var b = view.Snapshot;
        var row = g.Selected;
        var pulse = row.Rush;
        if (currentGroup?.Key != g.Key) { lastFocused = null; previousPlan = null; }
        currentGroup = g;
        bool multiple = g.Members.Count > 1;
        bool edit = g.Preview && !g.IsLive;
        UnisonPanel.Visibility = multiple || edit || g.IsLive ? Visibility.Visible : Visibility.Collapsed;
        FocusPanel.Visibility = Visibility.Visible;
        GroupTitle.Text = multiple ? $"UNISON · {g.Members.Count}人" : "ACT";
        CharacterChoice.IsEnabled = TargetChoice.IsEnabled = !g.IsLive;
        ActionHeading.Text = edit ? "技能计划" : g.IsLive ? "实际行动" : "准备行动";
        DamageHeading.Text = g.IsLive ? "实伤 / 预估" : "预计伤害";
        ResetPlan.Visibility = edit && RequestedSelection.Plan != null ? Visibility.Visible : Visibility.Collapsed;
        GaugeChoice.Visibility = edit && g.GaugeMatters ? Visibility.Visible : Visibility.Collapsed;
        GaugeChoice.Content = ActivePlan().HighGauge ? "量表上限 ▾" : "量表下限 ▾";
        PathChoice.Visibility = g.EndRush.Count > 1 && !g.IsLive ? Visibility.Visible : Visibility.Collapsed;
        PathChoice.Content = g.AllBonusesSelected ? "追加全中 ▾" :
            g.Members.Any(m => m.BonusSelected) ? "部分追加 ▾" : "常规增长 ▾";
        PathChoice.ToolTip = "点击切换全部追加或全部不追加。技能预演时，可在每行 RUSH 旁单独切换。";
        ShieldChoice.Visibility = g.ShieldBreaks.Count > 0 && !g.IsLive ? Visibility.Visible : Visibility.Collapsed;
        string BreakLabel((int Lane, int Slot) step) =>
            $"{step.Lane + 1}列{(step.Slot == 0 ? "普攻" : "EX" + step.Slot)}破盾";
        ShieldChoice.Content = (g.BreakAt is { } at ? BreakLabel(at) : "盾保留") + " ▾";
        ShieldChoice.ToolTip = "破盾当击不扣 HP。点击切换至 " + string.Join("、", g.ShieldBreaks.Select(BreakLabel)) + " 或盾保留";
        StunChoice.Visibility = edit && g.StunChoices > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (StunChoice.Visibility == Visibility.Visible)
            StunChoice.Content = $"强晕 {ActivePlan().StunChoice % g.StunChoices + 1}/{g.StunChoices} ▾";
        StatusChoice.Visibility = g.OtherStatus != null && !g.IsLive ? Visibility.Visible : Visibility.Collapsed;
        StatusChoice.Content = g.StatusHit ? "异常全中 ▾" : "异常未中 ▾";
        CriticalBar.Visibility = edit && g.CriticalWindows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (CriticalBar.Visibility == Visibility.Visible)
        {
            var labels = new List<ChoiceLabel> { new("未触发 · 量表就绪后无随机暴击") };
            int indexOfChoice = 0;
            foreach (var point in g.CriticalWindows)
            {
                var member = g.Members.First(m => m.Lane == point.Lane);
                string phase = point.Hit == 0 ? "普攻" : $"EX{member.Slot} 第 {point.Hit} 段";
                var forecast = member.Slot == 1 ? member.View.Ex1 : member.View.Ex2;
                if (point.Hit > 0 && forecast?.SkillTargets.Count > 1) phase += "全体暴击";
                labels.Add(new ChoiceLabel($"{member.Lane + 1} 列 · {Local(member.Actor.Unit.CharacterName)} · {phase}"));
                if (g.FirstCritical == point) indexOfChoice = labels.Count - 1;
            }
            bool updating = _updating;
            _updating = true;
            if (CriticalChoice.ItemsSource is not List<ChoiceLabel> previous || !previous.SequenceEqual(labels))
                CriticalChoice.ItemsSource = labels;
            CriticalChoice.SelectedIndex = indexOfChoice;
            _updating = updating;
        }
        StatusChoice.ToolTip = "切换本轮符合条件的异常和概率强晕。比较全部命中与均未命中两种情况，实际结果可逐目标不同。";
        var nextRows = g.Members.Select((a, i) => MakeRow(a, i, g, b, edit)).ToArray();
        if (QueueRows.ItemsSource is not QueueRow[] previousRows || !previousRows.SequenceEqual(nextRows))
            QueueRows.ItemsSource = nextRows;
        bool counting = g.IsLive && g.Members.Any(a => !a.Settled && a.GroupCount is int count && count < a.Rush.Groups);
        QueueTotal.Text = counting ? Measured(g.DisplayTotal) : g.MembersTotal is double sum ? GroupNumber(sum) : "—";
        if (!counting && g.Members.Any(m => !m.Settled && m.Lower.HasValue) && g.MembersTotal.HasValue)
            QueueTotal.Text = $"{GroupNumber(g.SumEdge(false))}–{GroupNumber(g.SumEdge(true))}";
        bool complete = g.Members.All(a => a.Settled);
        QueueLabel.Text = counting ? "本轮已确认实伤  ·  结算中" : g.ActualFinisher.HasValue ? "本轮实伤 · 含合击" :
            g.IsLive ? $"已确认 {GroupNumber(g.DisplayTotal)}  ·  {(complete ? "成员实伤" : "成员预计")}" :
            "成员期望 · 不含合击";
        var notes = new List<string>();
        if (g.OtherStatus is { } other)
        {
            var which = other.StatusHit ? "异常全中" : "异常未中";
            notes.Add(other.MembersTotal is double sumOther ? $"{which}时成员 {GroupNumber(sumOther)}" : $"{which}时 {other.Notice}");
        }
        if (g.EndRush.Count > 1 && multiple && g.ActualFinisher == null)
            notes.Add($"合击前 RUSH {g.Members[^1].Rush.After}（范围 {g.EndRush.Keys.Min()}–{g.EndRush.Keys.Max()}）");
        if (g.Finisher is { } finish)
        {
            notes.Add(finish.Minimum == finish.Maximum ? $"合击预估 {GroupNumber(finish.Minimum)}" :
                $"合击预估 {GroupNumber(finish.Minimum)}–{GroupNumber(finish.Maximum)}");
            if (!counting && g.MembersTotal.HasValue)
                notes.Add(g.Members.Any(m => !m.Settled && m.Lower.HasValue)
                    ? $"含合击约 {GroupNumber(g.SumEdge(false) + finish.Mean)}–{GroupNumber(g.SumEdge(true) + finish.Mean)}"
                    : $"含合击约 {GroupNumber(g.MembersTotal + finish.Mean)}");
            if (g.FinisherNet is { } net && net.Mean != finish.Mean) notes.Add($"敌方净扣 HP 约 {net.Mean:N0}");
            if (g.FinisherReflection > 0) notes.Add($"我方反伤约 {g.FinisherReflection:N0}");
            if (g.FinisherWeak is { } cut)
                notes.Add(cut.Low == cut.High ? $"合击预计 Weak 削减 {cut.Low:N0}" : $"合击预计 Weak 削减 {cut.Low:N0}–{cut.High:N0}");
        }
        FinisherRow.Visibility = g.ActualFinisher.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (g.ActualFinisher is long confirmed && g.RushAfterFinisher is int end)
        {
            int start = g.Members[^1].Rush.After;
            FinisherCount.Text = $"{g.Members.Count} 人";
            FinisherRush.Text = $"{start} → {end}";
            FinisherRate.Text = $"×{BaseMultiplier(b, start):0.00} → ×{BaseMultiplier(b, end):0.00}";
            FinisherDamage.Text = Measured(g.RecordedFinisher ?? confirmed);
            FinisherDamage.ToolTip = $"合击记录 {g.RecordedFinisher ?? confirmed:N0} · 扣血 {confirmed:N0}";
        }
        if (g.FinisherEvents.Length > 0)
            notes.Add("合击结算 · " + string.Join(" · ", StackLabels(g.FinisherEvents).Select(LocalEvent)));
        if (g.FinishIssue.Length > 0) notes.Add(g.FinishIssue);
        ImpactText.Text = ImpactSummary(g, b);
        if (complete && !counting && g.Members.All(m => m.Actual.HasValue))
        {
            long recorded = g.DisplayTotal;
            QueueTotal.Text = Measured(recorded);
            QueueTotal.ToolTip = $"记录伤害 {recorded:N0}";
            if (recorded > g.Confirmed)
                QueueLabel.Text = b.EnemyTeam.Hp > 0 ? g.ActualFinisher.HasValue ? "记录伤害 · 含合击" : "成员记录伤害" :
                    g.ActualFinisher.HasValue ? "记录伤害 · 含合击与过量" : "成员记录伤害 · 含过量";
        }
        else QueueTotal.ToolTip = null;
        FinishText.Text = string.Join("   ", notes);
        FinishText.ToolTip = FinishText.Text + "\n" + string.Join("   ", g.EndRush.Select(p => $"R{p.Key}  {p.Value:P1}"));
        PlanNotice.Visibility = g.Notice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool conflict = g.Members.Any(m => m.Issue.Length > 0);
        PlanNotice.SetResourceReference(Border.BackgroundProperty, conflict ? "AlertBack" : "PanelTile");
        NoticeText.SetResourceReference(TextBlock.ForegroundProperty, conflict ? "AlertInk" : "PanelGold");
        NoticeText.Text = g.Notice.Replace(row.Actor.Unit.CharacterName + " ·", Local(row.Actor.Unit.CharacterName) + " ·");
        UndoButton.Visibility = conflict && edit && previousPlan != null ? Visibility.Visible : Visibility.Collapsed;

        int index = g.Members.TakeWhile(a => a.Lane != g.Focus).Count();
        ShowFace(row);
        FocusName.Text = $"{Local(row.Actor.Unit.CharacterName)}   ·   第 {index + 1} 位出手";
        ActualSplit.Text = "";
        ActualSplit.ToolTip = null;
        if (row.NormalActual is long normal && row.DisplayDamage is long sumNow && row.Slot > 0)
        {
            var chosen = row.Slot == 1 ? row.View.Ex1 : row.View.Ex2;
            string skill;
            if (chosen is { SkillHasDamageEffect: false } && sumNow == normal)
            {
                var support = SupportRow(row.View, row.Slot, chosen.Skill, "", "", chosen.SelfHpDamage);
                skill = support.Summary;
                ActualSplit.ToolTip = support.Detail;
            }
            else
                skill = !row.Settled && sumNow == normal && row.Estimate > normal
                    ? $"预计 {GroupNumber(row.Estimate - normal)}" : Measured(sumNow - normal);
            ActualSplit.Text = $"普攻  {Measured(normal)}      EX{row.Slot}  {skill}";
        }
        FocusMetric.Text = row.DisplayDamage is long total && row.Recorded && (total != 0 || row.NormalActual.HasValue || row.Settled)
            ? $"已确认 {Measured(total)}" : row.Ex < 0 ? "" : $"出手 EX  {row.Ex}";
        var throughFocus = g.Members.Take(index + 1);
        var recent = throughFocus.SelectMany(a => StackLabels(a.Events)).TakeLast(3);
        EventText.Text = string.Join("  ·  ", recent.Select(LocalEvent));
        EventText.ToolTip = string.Join("\n", throughFocus.SelectMany((a, i) =>
            StackLabels(a.Events).Select(e => $"第 {i + 1} 位 · {LocalEvent(e)}")));
        if (lastFocused != g.Focus || row.Recorded && row.Slot != lastRecordedSlot)
        {
            var choice = row.Slot == 1 ? Ex1Forecast : row.Slot == 2 ? Ex2Forecast : NormalForecast;
            choice.IsChecked = true;
            lastFocused = g.Focus;
        }
        lastRecordedSlot = row.Recorded ? row.Slot : 0;
        DrawRush(g, row, pulse, b);

        string LocalEvent(string message)
        {
            int sep = message.IndexOf(' ');
            if (message.EndsWith(" 发动") && message.LastIndexOf(' ', message.Length - 4) is int start && start >= 0)
                return message[..(start + 1)] + Local(message[(start + 1)..^3]) + " 发动";
            if (message.StartsWith('R') && sep > 0)
            {
                int nameEnd = message.IndexOf(' ', sep + 1);
                if (nameEnd > sep) return message[..(sep + 1)] + Local(message[(sep + 1)..nameEnd]) + message[nameEnd..];
            }
            return sep > 0 ? Local(message[..sep]) + message[sep..] : message;
        }
    }

    private static string ImpactSummary(UnisonDisplay g, BattleSnapshot battle)
    {
        if (g.RecordedTotal is long raw && raw > g.Confirmed && battle.BattleMode is >= 1 and <= 4)
        {
            if (battle.EnemyTeam.Hp > 0)
                return $"净扣 HP {g.Confirmed:N0}   与记录相差 {raw - g.Confirmed:N0}";
            string part = g.ActualFinisher is long hp && g.RecordedFinisher > hp ? $"   合击扣血 {hp:N0}" : "";
            return $"实际扣血 {g.Confirmed:N0}   过量 {raw - g.Confirmed:N0}" + part;
        }
        string shieldNote = "";
        if (g.Members[^1].ShieldAfter is { } shield)
        {
            string amount = shield.Low == shield.High ? $"{shield.Low:N0}" : $"{shield.Low:N0}–{shield.High:N0}";
            shieldNote = $"成员出手后盾余 {amount}" + (g.ShieldBreaks.Count > 0 ? "   可切换破盾时机" : "");
        }
        if (g.HpAfterFinisher is not { Low: 0 } remaining || battle.EnemyTeam.Hp <= 0) return shieldNote;
        if (shieldNote.Length > 0) shieldNote += "   ";
        string Stage(bool certain)
        {
            for (int i = 0; i < g.Members.Count; i++)
                if (g.Members[i].HpAfter is { } hp && (certain ? hp.High : hp.Low) == 0) return $"第 {i + 1} 位";
            return "合击";
        }
        string earliest = Stage(false);
        long top = battle.EnemyTeam.Hp;
        if (remaining.High > 0)
            return shieldNote + $"{earliest}起可击破   本分支扣血 {top - remaining.High:N0}–{top:N0}";
        string by = Stage(true);
        return shieldNote + (by == earliest ? $"{by}可击破" : $"{earliest}起可击破 · 最迟{by}") + $"   本分支扣血 {top:N0}";
    }

    private QueueRow MakeRow(MemberStep s, int index, UnisonDisplay g, BattleSnapshot b, bool edit)
    {
        var skills = ClientSkillSelection.SelectCurrentExSkills(s.Actor);
        string left = SkillLabel(1, skills.Ex1);
        string right = SkillLabel(2, skills.Ex2);
        bool conflict = s.Issue.Length > 0;
        bool selected = g.Focus == s.Lane;
        string Caption(int i, int? cost, string issue)
        {
            if (s.Slot == i && s.Paid.HasValue) return $"EX{i} · 实际消耗 {s.Paid} · 出手 EX {s.Ex}";
            if (s.Ex < 0 && cost.HasValue) return $"EX{i} · 当前费用 {cost} · 出手余额待前序行动确认";
            if (issue.Length > 0) return issue;
            var skill = i == 1 ? skills.Ex1 : skills.Ex2;
            string price = skill?.Cost == 9999 ? "消耗全部 EX，最低 100" : cost.HasValue ? $"消耗 {cost}" : "费用未确定";
            // Eligibility is checked before the normal. The RUSH discount is charged
            // at the end of that normal, using the selected preview branch.
            if (edit && cost is int threshold && skill is not null && skill.Effects.Any(e => e.Type == 743) &&
                ClientSkillSelection.Cost(s.View.Snapshot, s.Actor, skill, s.Rush.AfterNormal) is int spend && spend != threshold)
                price = $"选技需 {threshold} · 预计消耗 {spend}";
            return s.Ex >= 0 ? $"EX{i} · {price} · 出手 EX {s.Ex}" : $"EX{i} · {price}";
        }
        string action = s.Slot switch { 1 => left, 2 => right, _ => "普攻" };
        string status = s.Settled ? "✓ 已结算" : s.Recorded ? "行动中" : g.IsLive ? "预计" : "点击查看";
        if (!s.Settled && s.GroupCount is int hits) status = $"{hits} / {s.Rush.Groups} 段";
        string range = s.BonusChance > 0 ? $"普通攻击额外 +1 的概率 {s.BonusChance:P1}" : "";
        if (edit && s.BonusChance > 0)
            range += "  ·  点击切换本人的追加 RUSH，右侧结果已计入所选分支";
        if (s.Actual is long actual && s.Recorded)
            range += s.RecordedDamage > actual ? $"  ·  记录伤害 {s.RecordedDamage:N0}，扣血 {actual:N0}" : $"  ·  实伤 {actual:N0}";
        if (s.ShieldAfter is { } shield) range += $"  ·  盾余 {shield.Low:N0}–{shield.High:N0}";
        if (g.OtherStatus is { } alt && alt.Members[index].Estimate != s.Estimate)
            range += $"  ·  异常{(alt.StatusHit ? "全中" : "未中")}时 {GroupNumber(alt.Members[index].Estimate)}";
        string pending = s.DisplayDamage is > 0 && s.Recorded && !s.Settled && !s.GroupCount.HasValue && s.Estimate is > 0
            ? $"已确认 {GroupNumber(s.DisplayDamage)}" : status;
        bool measured = s.Settled || s.Recorded && (s.DisplayDamage is > 0 || s.NormalActual.HasValue);
        string damage = measured ? Measured(s.DisplayDamage) : GroupNumber(s.Estimate);
        if (!measured && s.Lower.HasValue) damage = $"{GroupNumber(s.Lower)}–{GroupNumber(s.Upper)}";
        if (g.IsLive && s.Recorded && !measured) damage = "≈" + damage;
        string label = s.Recorded && s.Slot > 0 ? "普攻 + " + action : action;
        if (g.IsLive && !s.Recorded) label = "计划 " + action;
        if (!s.Recorded && g.IsLive) damage = "≈" + damage;
        var r = s.Rush;
        return new QueueRow(s.Lane, (index + 1).ToString(), Local(s.Actor.Unit.CharacterName), ActorLabel(s.Actor),
            Emblems[Math.Clamp(s.Actor.Unit.Attribute, 0, 6)], portraits.GetValueOrDefault(s.Actor.Unit.Id),
            selected, s.Settled, conflict, edit, s.Slot, left, right,
            s.View.Ex1 != null, s.View.Ex2 != null, Caption(1, s.Cost1, s.View.Ex1Issue), Caption(2, s.Cost2, s.View.Ex2Issue),
            s.Ex < 0 ? "—" : I(s.Ex),
            conflict ? "—" : $"{r.Before} → {r.After}",
            conflict ? "" : $"×{BaseMultiplier(b, r.Before):0.00} → ×{BaseMultiplier(b, r.After):0.00}",
            damage, label, pending, range.Length > 0 ? range.TrimStart(' ', '·') : s.Issue,
            edit && s.BonusChance > 0, s.BonusSelected);
    }

    private void DrawRush(UnisonDisplay g, MemberStep step, RushPath path, BattleSnapshot snapshot)
    {
        HitArea.Visibility = Visibility.Collapsed;
        PacketText.Text = "";
        RushSteps.ToolTip = null;
        if (step.Issue.Length > 0) { RushSteps.ItemsSource = null; return; }
        string Multiplier(int r) => $"×{ClientAttributeFormula.CalculateRushMultiplier(snapshot.Calculation, step.Actor, r, r):0.00}";
        string Tag(int r) => $"R{r}  {Multiplier(r)}";
        var summary = new List<HitCell> { new("普攻", Tag(path.Before)) };
        if (step.Slot != 0)
        {
            var skill = step.Slot == 1 ? step.View.Ex1 : step.View.Ex2;
            string label = SkillLabel(step.Slot, skill?.Skill);
            summary.Add(new(path.Groups == 0 ? label : $"{label} · {path.Groups} 段",
                path.Groups > 0 ? Tag(path.SkillStart) : skill is { SkillHasDamageEffect: false } ? "技能效果" : "—"));
            if (path.Groups > 1)
                RushSteps.ToolTip = string.Join("\n", Enumerable.Range(0, path.Groups).Select(i =>
                    $"第 {i + 1} 段    {Tag(path.At(i))}" + (i < path.Blocked ? "  屏障" : "")));
        }
        string after = step == g.Members[^1] ? (g.Members.Count == 1 ? "行动后" : "交给合击") : "下一位";
        summary.Add(new(after, $"R{path.After}  ×{BaseMultiplier(snapshot, path.After):0.00}"));
        var summaryRows = summary.ToArray();
        if (RushSteps.ItemsSource is not HitCell[] previousSummary || !previousSummary.SequenceEqual(summaryRows))
            RushSteps.ItemsSource = summaryRows;
        if (path.Blocked > 0)
        {
            HitArea.Visibility = Visibility.Visible;
            PacketText.Text = $"前 {path.Blocked} 段被屏障吸收 · {path.Groups - path.Blocked} 段推进 RUSH";
        }
        if (path.Groups <= 1)
        {
            HitStrip.ItemsSource = null;
            HitProgress.Visibility = RushGraph.Visibility = Visibility.Collapsed;
            return;
        }
        RushGraph.Visibility = step.GroupCount.HasValue && !step.Settled ? Visibility.Collapsed : Visibility.Visible;
        if (RushGraph.Visibility == Visibility.Visible) PaintRushGraph(path, snapshot, step.Actor);
        HitArea.Visibility = Visibility.Visible;
        HitProgress.Visibility = step.GroupCount.HasValue && !step.Settled ? Visibility.Visible : Visibility.Collapsed;
        HitProgress.Maximum = path.Groups;
        HitProgress.Value = step.GroupCount.GetValueOrDefault();
        if (step.GroupCount is int count && !step.Settled)
        {
            var series = step.Slot == 1 ? step.View.Ex1 : step.View.Ex2;
            int recipients = series?.SkillTargets.Count ?? 0;
            PacketText.Text = $"第 {count}/{path.Groups} 段 · {step.Packets}/{path.Groups * recipients} 命中 · 本段实伤 {step.LastGroup:N0}";
            var cells = new List<HitCell> { new("刚命中", Tag(path.At(count - 1))) };
            if (count < path.Groups) cells.Add(new("下一段", Tag(path.At(count))));
            var cellRows = cells.ToArray();
            if (HitStrip.ItemsSource is not HitCell[] previousCells || !previousCells.SequenceEqual(cellRows))
                HitStrip.ItemsSource = cellRows;
        }
        else
        {
            int[] segments = path.Groups <= 6 ? Enumerable.Range(0, path.Groups).ToArray() :
                new[] { 0, 1, path.Groups / 2, path.Groups - 2, path.Groups - 1 };
            var crossing = (step.Slot == 1 ? step.View.Ex1 : step.View.Ex2)?.RushSisterActivation;
            var supportSegments = crossing is { } first
                ? first.Later.Select(s => s.AfterSegment).Prepend(first.AfterSegment).ToArray() : Array.Empty<int>();
            var firstCritical = g.FirstCritical?.Lane == step.Lane ? g.FirstCritical.Value.Hit : 0;
            if (path.Groups > 6)
                segments = segments.Append(firstCritical - 1).Concat(supportSegments)
                    .Where(i => i >= 0 && i < path.Groups).Distinct().OrderBy(i => i).ToArray();
            var segmentRows = segments.Select(i =>
            {
                string title = firstCritical == i + 1 ? "首暴" : supportSegments.Contains(i) ? "支援" : $"第 {i + 1} 段";
                return new HitCell($"{title} · R{path.At(i)}", i < path.Blocked ? "屏障" : Multiplier(path.At(i)));
            }).ToArray();
            if (HitStrip.ItemsSource is not HitCell[] previousSegments || !previousSegments.SequenceEqual(segmentRows))
                HitStrip.ItemsSource = segmentRows;
        }
    }

    private void GraphResized(object sender, SizeChangedEventArgs e)
    {
        if (currentGroup is { } g && g.Selected.Rush.Groups > 1 && _snapshot != null)
            PaintRushGraph(g.Selected.Rush, _snapshot, g.Selected.Actor);
    }

    private void PaintRushGraph(RushPath path, BattleSnapshot b, ActorSnapshot actor)
    {
        var canvas = RushGraph;
        canvas.Children.Clear();
        if (canvas.ActualWidth <= 0) return;
        int[] stops = path.Groups <= 6 ? Enumerable.Range(0, path.Groups).ToArray() :
            new[] { 0, 1, path.Groups / 2, path.Groups - 2, path.Groups - 1 };
        double[] rates = stops.Select(i => (double)ClientAttributeFormula.CalculateRushMultiplier(
            b.Calculation, actor, path.At(i), path.At(i))).ToArray();
        double min = rates.Min(), max = rates.Max();
        var line = new System.Windows.Shapes.Polyline { Stroke = (Brush)FindResource("RushMint"), StrokeThickness = 2 };
        canvas.Children.Add(line);
        for (int i = 0; i < rates.Length; i++)
        {
            double x = (i + .5) * canvas.ActualWidth / rates.Length;
            double y = max == min ? 13 : 21 - (rates[i] - min) * 15 / (max - min);
            line.Points.Add(new Point(x, y));
            double d = i == rates.Length - 1 ? 10 : 7;
            var dot = new System.Windows.Shapes.Ellipse { Width = d, Height = d,
                Fill = (Brush)FindResource(i == rates.Length - 1 ? "PanelGold" : "RushMint") };
            Canvas.SetLeft(dot, x - d / 2);
            Canvas.SetTop(dot, y - d / 2);
            canvas.Children.Add(dot);
        }
    }
}

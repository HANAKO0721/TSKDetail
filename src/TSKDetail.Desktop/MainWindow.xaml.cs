using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

public partial class MainWindow : Window
{
    private const string QueueDamageLabel = "队列伤害";
    private BattleSnapshot? _snapshot;
    private OverlayInput? _input;
    private OverlayControls? _controls;
    private ResourceDictionary? _pearlTheme;
    private bool _interactive;
    private bool _closing;
    private bool _updating;
    private static readonly string ReaderVersion = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
    private OverlaySelection _selection = new(null, null, true, 0);

    public OverlaySelection RequestedSelection => Volatile.Read(ref _selection);

    public MainWindow()
    {
        InitializeComponent();
        LiveTab.Click += (_, _) => FollowSelection.IsChecked = true;
        CharacterChoice.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent,
            new MouseButtonEventHandler(RedirectCapturedControlPress), handledEventsToo: true);
        TargetChoice.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent,
            new MouseButtonEventHandler(RedirectCapturedControlPress), handledEventsToo: true);
        SetUnavailableForecasts("等待战斗数据");
        Rect area = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width - 32));
        Height = Math.Min(Height, area.Height - 48);
        MinHeight = Math.Min(MinHeight, Height);
        Left = Math.Max(area.Left, area.Right - Width - 16);
        Top = area.Top + 24;
        SourceInitialized += (_, _) =>
        {
            _input = new OverlayInput(this, () => ChangeInteraction("hotkey"));
            _controls = new OverlayControls(this) { Owner = this };
            _controls.Closed += (_, _) =>
            {
                if (!_closing) RequestClose("controls-window");
            };
            _interactive = !_input.HasHotkey;
            LogWindowEvent("hotkey-registration", $"registered={_input.HasHotkey};code={_input.RegistrationError}");
            ApplyInteraction();
        };
        Loaded += (_, _) =>
        {
            if (_controls is null) return;
            new WindowInteropHelper(_controls).EnsureHandle();
            PositionControls();
            _controls.Show();
        };
        LocationChanged += (_, _) => PositionControls();
        SizeChanged += (_, _) => PositionControls();
        StateChanged += (_, _) => Dispatcher.InvokeAsync(PositionControls, DispatcherPriority.Loaded);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(PositionControls, DispatcherPriority.Loaded);
        Closing += (_, _) =>
        {
            _closing = true;
            LogWindowEvent("window-closing");
        };
        Closed += (_, _) => _input?.Dispose();
    }

    public void ShowState(string message)
    {
        BattleStatus.Text = message;
        if (_snapshot is null) SetUnavailableForecasts(message);
    }

    internal void ShowGameReaderState(bool connected, string? issue) => UpdateStatus.Text =
        connected ? issue ?? "已连接游戏读取组件 · 等待战斗指令" : "等待本机游戏读取组件";

    internal void SetSampleStatus(BattleSampleStatus status, string? version = null)
    {
        string saved = status.SavedAt is { } time ? $" · 最近保存 {time.ToLocalTime():HH:mm:ss}" : "";
        string counts = $"{status.Characters} 角色 / {status.Sisters} 姐妹{saved}";
        SamplingStatus.Visibility = Visibility.Visible;
        if (version is null)
            SamplingStatus.Text = status.Issue is { } issue ? $"本机采样 · {issue}" : $"本机采样 · {counts}";
        else
            SamplingStatus.Text = $"本机采样 · {version} · {counts}" + (status.Issue is { } warning ? $" · {warning}" : "");
    }

    public void ClearBattle(string message)
    {
        if (_snapshot is not null) ResetBattleSelection();
        _snapshot = null;
        ResetGroup();
        portraits.Clear();
        ResourceHp.Text = ResourceEx.Text = ResourceRush.Text = "—";
        ((System.Windows.Media.ScaleTransform)HpBar.RenderTransform).ScaleX = 0;
        ((System.Windows.Media.ScaleTransform)ExBar.RenderTransform).ScaleX = 0;
        CharacterChoice.ItemsSource = null;
        TargetChoice.ItemsSource = null;
        TeamSummary.Text = "—";
        TeamSummary.ToolTip = null;
        TeamDetails.Text = "";
        ActionTimeline.Text = "";
        ClearSelection();
        UpdateStatus.Text = "";
        ShowState(message);
    }

    public bool Render(ComputedBattleView view)
    {
        if (view.SelectionRevision != RequestedSelection.Revision) return false;
        BattleSnapshot snapshot = view.Snapshot;
        if (_snapshot?.BattleInstance != snapshot.BattleInstance) BodyScroll.ScrollToTop();
        _snapshot = snapshot;
        _updating = true;
        try
        {
            UpdateChoices(CharacterChoice, snapshot.Players);
            UpdateChoices(TargetChoice, snapshot.Enemies);
            CharacterChoice.SelectedIndex = view.ActorIndex;
            TargetChoice.SelectedIndex = view.TargetIndex;
        }
        finally { _updating = false; }
        string stage = view.Round is { } round
            ? $"CT {round.Turn} · {round.Stage}{(round.IsSettling ? " · 本轮记录" : "")}"
            : snapshot.Scene == 9 ? "等待行动" : "行动结算中";
        if (view.Round?.SelectedAction?.ExSlot is int selectedSlot) stage += $" · EX{selectedSlot} 已选";
        string battleStatus = view.IsDamageChallenge
            ? $"伤害挑战 · 敌方 HP 固定 · {stage}"
            : $"WAVE {view.Round?.Wave ?? snapshot.Wave} · {stage}";
        if (view.IsDefeatAttack)
            battleStatus = snapshot.EnemyTeam.RemainingDefeats is int remaining
                ? $"剩余击破数 {I(remaining)} · {battleStatus}"
                : $"剩余击破数未取得 · {battleStatus}";
        BattleStatus.Text = battleStatus;
        string teamHpLabel = view.IsDefeatAttack ? "我方队伍 HP" : "我方 HP";
        TeamSummary.Text = $"{teamHpLabel} {N(snapshot.PlayerTeam.Hp)}/{N(snapshot.PlayerTeam.MaxHp)}    EX {snapshot.PlayerTeam.EffectiveEx}    RUSH {snapshot.PlayerTeam.Rush}";
        TeamSummary.ToolTip = $"HP {snapshot.PlayerTeam.Hp}/{snapshot.PlayerTeam.MaxHp}\n主 EX {snapshot.PlayerTeam.Ex}/{snapshot.PlayerTeam.MaxEx} · 附加条 {snapshot.PlayerTeam.SkillSubEx + snapshot.PlayerTeam.FieldSubEx}";
        TeamDetails.Text = FormatTeamDetails(snapshot);
        string rules = snapshot.ClientRulesVersion is { } version && version != snapshot.ClientVersion ? $" · 等价规则 {version}" : "";
        UpdateStatus.Text = $"只读 · 适配 {snapshot.ClientVersion}{rules} · {snapshot.CapturedAt.ToLocalTime():HH:mm:ss}";
        RenderUnison(view);
        var detail = DetailView(view);
        if (detail.ActorIndex >= 0) RenderSelection(detail);
        else ClearSelection();
        RenderPrediction(detail);
        if (view.Round?.Settlement != null || view.Round?.Rumble.Length > 0 || view.Round?.WaveResult.Length > 0)
            ActionTimeline.Text = FormatActionTimeline(view.Round);
        return true;
    }

    private ComputedBattleView DetailView(ComputedBattleView view) =>
        view.Group is { } display && (display.Preview || !display.IsLive || RequestedSelection.FollowGame || RequestedSelection.Plan?.Key == display.Key)
            ? display.Selected.View : view;

    internal bool RenderManaged(ComputedBattleView view, string? captureIssue = null, BattleSampleStatus? sampleStatus = null)
    {
        if (_snapshot is { } shown && shown.BattleInstance != view.Snapshot.BattleInstance)
        {
            ResetGroup();
            if (!RequestedSelection.FollowGame)
            {
                ResetBattleSelection();
                return false;
            }
        }
        if (!Render(view)) return false;
        string source = string.IsNullOrEmpty(captureIssue) ? "实战预测" : "已读取战场";
        if (!string.IsNullOrEmpty(captureIssue))
        {
            source = captureIssue;
            var detail = DetailView(view);
            ForecastRow Explain(RadioButton control, string label, bool known, string reason)
            {
                if (known || reason.Contains("消耗") || reason.Contains("未解锁") || reason.Contains("冷却") || reason.Contains("封印"))
                    return (ForecastRow)control.Content;
                return UnavailableForecast(label, captureIssue);
            }
            UpdateForecasts(Explain(NormalForecast, "普攻", detail.Normal?.Outcome != null, detail.NormalIssue),
                Explain(Ex1Forecast, "EX1", detail.Ex1 != null, detail.Ex1Issue),
                Explain(Ex2Forecast, "EX2", detail.Ex2 != null, detail.Ex2Issue));
        }
        if (view.Snapshot.ManagedReaderVersion is { Length: > 0 } reader && reader != ReaderVersion)
        {
            source = "请同步更新读取器 · " + source;
            UpdateStatus.ToolTip = $"读取器 {reader} · 桌面 {ReaderVersion}。请同时更新两个组件。\n{captureIssue}".TrimEnd();
        }
        else UpdateStatus.ToolTip = captureIssue;
        UpdateStatus.Text = $"{source} · {view.Snapshot.ClientVersion} · {view.Snapshot.CapturedAt.ToLocalTime():HH:mm:ss}";
        if (sampleStatus is { } samples)
            SetSampleStatus(samples, view.Snapshot.ClientVersion);
        else
            SamplingStatus.Visibility = Visibility.Collapsed;
        return true;
    }

    internal string DisplayedForecasts()
    {
        static string Read(RadioButton control)
        {
            var row = (ForecastRow)control.Content;
            string value = row.Status.Length > 0 ? row.Status : row.Effects.Length > 0 ? row.Effects :
                $"{row.NonCritical}/{row.Critical}/{row.Expected}";
            return row.Note.Length == 0 ? value : $"{value} ({row.Note})";
        }
        string issue = UpdateStatus.ToolTip is string warning ? $";capture={warning}" : "";
        return $"normal={Read(NormalForecast)};ex1={Read(Ex1Forecast)};ex2={Read(Ex2Forecast)}{issue}";
    }

    private static string FormatTeamDetails(BattleSnapshot snapshot)
    {
        var lines = new List<string>();
        AddBrand("我方", snapshot.PlayerTeam);
        AddBrand("敌方", snapshot.EnemyTeam);
        if (snapshot.Stage is { IsSoloRaid: true } && snapshot.EnemyTeam.WeakGauge is { } weak)
        {
            string state = weak.IsBreaking == true ? "Weak 击破结算中" :
                weak.IsBroken ? $"BREAK 已过 {weak.BreakElapsedCt}/{weak.RecoveryTime} CT" :
                weak.IsWarning ? $"Weak {weak.Value:N0}/{weak.Maximum:N0}" : $"Weak 上限 {weak.Maximum:N0}";
            if (weak is { IsWarning: true, IsBreaking: false } &&
                snapshot.EnemyTeam.WeakGaugeRaw?.Phases.FirstOrDefault()?.SpecialTriggers.FirstOrDefault()?.Type == 1)
            {
                // The opening banner shows the limit. CheckCT fires after the counter passes it.
                int left = weak.WarningLimit - Math.Max(0, weak.WarningElapsedCt - 1);
                state += left > 0 ? $" · 距 SP {left} CT" : " · SP 结算中";
            }
            if (snapshot.EnemyTeam.WeakHpState is { MinimumHp: > 0 } floor)
                state += $" · 锁血 {floor.MinimumHp:N0}";
            if (ClientWeakGauge.OnlyActionDebits(weak))
            {
                state += " · 按行动削减";
                if (weak.IsWarning && weak.IsBreaking == false)
                {
                    var cuts = new List<string>();
                    foreach (var ally in snapshot.Players.Where(a => !a.IsDead && !a.IsDefeated))
                    {
                        if (ClientWeakGauge.TryProjectEvent(weak, ally, weak.Value, WeakGaugeAction.AttackAction,
                            0, 0, snapshot.Calculation.CorrectionDivisor, out var reduction, out _))
                            cuts.Add($"{ally.Lane + 1}号 {reduction.Reduction:N0}");
                    }
                    if (cuts.Count > 0) state += " · 普攻 " + string.Join("、", cuts);
                }
            }
            lines.Add(state);
        }
        foreach (SisterSnapshot sister in snapshot.Sisters)
        {
            string name = Local(ClientSisterTriggers.SisterName(sister));
            string gauge = sister.MaxGauge > 0 ? $"{sister.Gauge}/{sister.MaxGauge}" : $"{sister.Gauge}（上限待取得）";
            string line = $"Sister {name} · 量表 {gauge} · 已发动 {sister.SkillUses} 次";
            if (sister is { NormalAttackGaugeGainRuleCount: > 0, NormalAttackGaugeGainMinimum: int minimum,
                NormalAttackGaugeGainMaximum: int maximum })
                line += $" · 下次我方普攻增加 {FormatRange(minimum, maximum)}";
            lines.Add(line);
        }
        return string.Join("\n", lines);

        void AddBrand(string side, TeamSnapshot team)
        {
            if (team.FirstElementalBrandValues is not { Length: > 0 } || team.ElementalBrandLevel is not int level)
                return;

            string line = $"{side}属性星纹 Lv.{level}";
            if (team.ElementalBrandProgress is { } progress)
            {
                if (progress.MaxLevel > 0) line += $"/{progress.MaxLevel}";
                if (progress.FragmentGoal > 0 && (progress.MaxLevel <= 0 || level < progress.MaxLevel))
                {
                    line += $" · 碎片 {progress.Fragments.Count}/{progress.FragmentGoal}";
                    var names = progress.Fragments.Select(fragment => fragment switch
                    {
                        1 => "火", 2 => "水", 3 => "雷", 4 => "光", 5 => "暗", 6 => "通配", _ => ""
                    }).ToArray();
                    if (names.Length > 0 && names.All(name => name.Length > 0))
                        line += $"（{string.Join("、", names)}）";
                }
            }
            lines.Add(line);
        }
    }

    private static void UpdateChoices(ComboBox box, IReadOnlyList<ActorSnapshot> actors)
    {
        var options = actors.Select(a => new ChoiceLabel($"{a.Lane + 1} · {Local(string.IsNullOrWhiteSpace(a.Unit.CharacterName) ? DisplayName(a.Unit) : a.Unit.CharacterName)}")).ToArray();
        if (box.ItemsSource is not ChoiceLabel[] previous || !previous.SequenceEqual(options))
            box.ItemsSource = options;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _snapshot is null) return;
        var plan = RequestedSelection.Plan;
        RequestSelection(false, true, plan is null ? null : plan with { Inspect = null });
        ClearSelection();
        SetUnavailableForecasts("正在计算");
    }

    private void FollowChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _updating) return;
        bool follow = FollowSelection.IsChecked == true;
        RequestSelection(follow, !follow, null);
    }

    private void ResetBattleSelection()
    {
        RequestSelection(true, false, null);
        previousPlan = null;
    }

    private void RequestSelection(bool follow, bool preview, UnisonPlan? plan)
    {
        var previous = RequestedSelection;
        int? actor = follow ? null : _snapshot?.Players.ElementAtOrDefault(CharacterChoice.SelectedIndex)?.Lane;
        int? target = follow ? null : _snapshot?.Enemies.ElementAtOrDefault(TargetChoice.SelectedIndex)?.Lane;
        _updating = true;
        try
        {
            FollowSelection.IsChecked = follow;
            if (preview) PreviewTab.IsChecked = true;
            else LiveTab.IsChecked = true;
        }
        finally { _updating = false; }
        Volatile.Write(ref _selection, new OverlaySelection(actor, target, follow, previous.Revision + 1)
        {
            Preview = preview, Plan = plan
        });
        lastFocused = null;
        if (follow) previousPlan = null;
    }

    private void ClearSelection()
    {
        StatRows.ItemsSource = null;
        EffectRows.ItemsSource = null;
        TargetEffectRows.ItemsSource = null;
        ActorEffectsHeading.Text = "";
        TargetEffectsHeading.Text = "";
        EffectsTitle.Text = "效果明细";
        EffectsSummary.Text = "—";
        NoEffectsText.Text = "等待战斗数据";
        FieldDetails.Text = "";
        CharacterState.Text = "";
        PanelAttack.Text = PanelExGain.Text = PanelCritical.Text = PanelCriticalDamage.Text = PanelCt.Text = "—";
        PanelStatus.Text = "";
        SkillsText.Text = "—";
        SkillDescriptionText.Text = "—";
    }

    private void RenderSelection(ComputedBattleView view)
    {
        BattleSnapshot snapshot = view.Snapshot;
        ActorSnapshot actor = snapshot.Players[view.ActorIndex];
        UnitParameters unit = actor.Unit;
        PanelValues? panel = view.Panel;
        string attack = I(panel?.Attack);
        string criticalChance = panel is null ? "—" : ProbabilityPercent(panel.Critical, snapshot.Calculation.ProbabilityDivisor);
        string criticalDamage = panel is null ? "—" : "×" + panel.CriticalMultiplier.ToString("0.##", CultureInfo.InvariantCulture);
        string actionCt = FormatRange(panel?.CtMinimum, panel?.CtMaximum);
        PanelAttack.Text = attack;
        PanelExGain.Text = I(panel?.ExGain);
        PanelCritical.Text = criticalChance;
        PanelCriticalDamage.Text = criticalDamage;
        PanelCt.Text = actionCt.Replace('～', '–');
        PanelStatus.Text = view.PanelIssue;
        var rows = new[]
        {
            new StatRow("编成 HP", I(unit.Hp), snapshot.BattleMode switch
            {
                1 or 2 or 3 or 4 or 6 or 7 => "队伍共享",
                5 when actor.NoteBattleMode == 5 && actor.MaxHp > 0 => $"{I(actor.Hp)}/{I(actor.MaxHp)}",
                5 when actor.NoteBattleMode.HasValue && actor.NoteBattleMode != 5 => "队伍共享",
                _ => "—"
            }),
            new StatRow("ATK", I(unit.Attack), attack),
            new StatRow("基础 ATK", I(unit.Attack), panel is null ? "—" : I(panel.BaseAttack)),
            new StatRow("暴击原值", Percent(unit.Critical, snapshot.Calculation.CorrectionDivisor), panel is null ? "—" : Percent(panel.Critical, snapshot.Calculation.CorrectionDivisor)),
            new StatRow("实际暴击率", ProbabilityPercent(unit.Critical, snapshot.Calculation.ProbabilityDivisor), criticalChance),
            new StatRow("暴击倍率", "×" + ClientStatFormula.BaseCriticalMultiplier.ToString("0.##", CultureInfo.InvariantCulture), criticalDamage),
            new StatRow("初始 CT", FormatRange(unit.InitialCtMinimum, unit.InitialCtMaximum), "仅开场"),
            new StatRow("行动 CT", FormatRange(unit.CtMinimum, unit.CtMaximum), actionCt),
            new StatRow("本次已定 CT", "按次确定", I(actor.CurrentSpeed)),
            new StatRow("距离行动", "战斗中变化", $"{actor.RemainingNotes} 格"),
            new StatRow("初始 EX", I(unit.InitialEx), "仅开场"),
            new StatRow("EX 上限", I(unit.MaxEx), $"{I(snapshot.PlayerTeam.MaxEx)}（队伍主条）"),
            new StatRow("EX 上升", I(unit.ExGain), panel?.ExGain is int exGain ? I(exGain) : "—"),
            new StatRow("重量", I(unit.Weight), panel?.Weight is int weight ? I(weight) : "—")
        };
        if (StatRows.ItemsSource is not StatRow[] previous || !previous.SequenceEqual(rows)) StatRows.ItemsSource = rows;
        var stateNotes = new List<string>();
        if (actor.IsDefeated || actor.IsDead) stateNotes.Add("已退场");
        else if (snapshot.Command.ArrivalLanes?.Contains(actor.Lane) == true && snapshot.Scene == 9) stateNotes.Add("本次 ACT 候选");
        if ((actor.NoteStatus & 4) != 0) stateNotes.Add("超蓄力");
        else if ((actor.NoteStatus & 2) != 0) stateNotes.Add("已蓄力");
        if (actor.Awakening is { MaxGauge: > 0 } state)
            stateNotes.Add($"固有条 {state.Gauge}/{state.MaxGauge} · {(state.IsAwakened ? "固有状态生效中" : "未发动")}");
        if (actor.TenkeiState is { Enabled: true } tenkei) stateNotes.Add($"天启 Lv.{tenkei.Level}/{tenkei.MaxLevel}");
        if (actor.Reincarnation is { Enabled: true } reincarnation) stateNotes.Add($"轮回 Lv.{reincarnation.Level}/{reincarnation.Maximum}");
        if (actor.Delusion is { Enabled: true } delusion) stateNotes.Add($"妄想 Lv.{delusion.Level}/{delusion.Maximum}");
        if (actor.Craving is { Enabled: true } craving) stateNotes.Add($"渴望 Lv.{craving.Level}/{craving.Maximum}");
        if (actor.ExplosionLevel is int explosion) stateNotes.Add($"爆裂 Lv.{explosion}/{actor.ExplosionMax}");
        if (actor.HolyBell is { Enabled: true } holyBell) stateNotes.Add($"圣钟 Lv.{holyBell.Level}/{holyBell.Maximum}");
        if (actor.Renki is int renki) stateNotes.Add($"练气 {renki}/{actor.RenkiMaximum}");
        if (actor.SumiLevel is int sumi) stateNotes.Add($"墨染 Lv.{sumi}/{actor.SumiMaximum}");
        if (actor.IsMochi) stateNotes.Add($"追加段数 {actor.MochiCount}");
        CharacterState.Text = string.Join(" · ", stateNotes);

        var skills = ClientSkillSelection.SelectCurrentExSkills(actor);
        SkillsText.Text = FormatSkill(actor, 1, skills.Ex1) + "\n" + FormatSkill(actor, 2, skills.Ex2);
        SkillDescriptionText.Text = string.Join("\n\n", SkillDescriptions(skills, snapshot.Sisters));
        EffectDisplayRow[] effects = view.Effects;
        EffectDisplayRow[] targetEffects = view.TargetEffects;
        if (EffectRows.ItemsSource is not EffectDisplayRow[] previousEffects || !previousEffects.SequenceEqual(effects))
            EffectRows.ItemsSource = effects;
        if (TargetEffectRows.ItemsSource is not EffectDisplayRow[] previousTargetEffects || !previousTargetEffects.SequenceEqual(targetEffects))
            TargetEffectRows.ItemsSource = targetEffects;
        ActorEffectsHeading.Text = effects.Length > 0 ? $"角色 · {DisplayName(unit)}" : "";
        TargetEffectsHeading.Text = targetEffects.Length > 0 && snapshot.Enemies.ElementAtOrDefault(view.TargetIndex) is { } target
            ? $"目标 · {ActorLabel(target)}" : "";
        int fieldCount = view.FieldDetails.Length;
        int effectCount = effects.Length + targetEffects.Length + fieldCount;
        EffectsTitle.Text = $"效果明细 · {effectCount} 项";
        NoEffectsText.Text = effectCount == 0 ? "暂无已读取效果" : "";
        FieldDetails.Text = fieldCount == 0 ? "" : "场地效果 · 所选角色\n" + string.Join("\n\n", view.FieldDetails);
        string[] summary = effects.Where(effect => effect.IsSummaryCandidate).Take(2).Select(effect => effect.Title).ToArray();
        if (summary.Length > 0)
        {
            int more = effectCount - summary.Length;
            EffectsSummary.Text = string.Join(" · ", summary) + (more > 0 ? $" · +{more} 项" : "");
        }
        else
        {
            EffectsSummary.Text = effects.Length + targetEffects.Length > 0 ? $"生效条目 {effectCount} 项 · 展开查看" :
                fieldCount > 0 ? $"场地效果 {fieldCount} 项" : NoEffectsText.Text;
        }
    }

    private void RenderPrediction(ComputedBattleView view)
    {
        bool? PickedStatus(int slot) =>
            currentGroup is { Preview: true, IsLive: false, OtherStatus: not null } plan && plan.Selected.Slot == slot
                ? plan.StatusHit : null;
        ForecastRow normal = FormatNormalPrediction(view, currentGroup is { Members.Count: > 1 });
        ForecastRow ex1 = FormatSkillPrediction(view, 1, PickedStatus(1));
        ForecastRow ex2 = FormatSkillPrediction(view, 2, PickedStatus(2));
        if (view.Round is { IsSettling: true } round)
        {
            if (round.SelectedAction is { } observed)
            {
                string reading = NormalReading(observed);
                string target = observed.Target is { } enemy ? $" · 目标 {ActorLabel(enemy)}" : "";
                normal = view.Normal is null
                    ? new ForecastRow("普攻", "", "", "", "", reading, reading + target, Status: reading)
                    : WithContext(normal, $"普攻前试算 · {reading}", reading + target);
            }
            else if (view.Normal is not null)
            {
                normal = WithContext(normal, "指令时试算");
            }
            ex1 = WithExContext(view, round, ex1, 1);
            ex2 = WithExContext(view, round, ex2, 2);
        }

        ActionTimeline.Text = FormatActionTimeline(view.Round);
        UpdateForecasts(normal, ex1, ex2);
    }

    private static ForecastRow WithExContext(ComputedBattleView view, BattleRoundDisplay round, ForecastRow row, int slot)
    {
        bool selected = round.SelectedAction?.ExSlot == slot;
        ClientActionPrediction? action = slot == 1 ? view.Ex1 : view.Ex2;
        if (action is null)
            return selected ? WithContext(row, $"EX{slot} 已选") : row;

        string moment = round.Origin switch
        {
            BattlePredictionOrigin.Command => "指令时试算",
            BattlePredictionOrigin.LockedNormal => "普攻锁定后试算",
            BattlePredictionOrigin.BeforeEx => "施放前试算",
            _ => ""
        };
        if (selected) moment = $"EX{slot} 已选 · {moment}";
        if (selected && round.Origin is BattlePredictionOrigin.Command or BattlePredictionOrigin.LockedNormal)
            moment += " · 未取得施放前帧";

        ClientActionPrediction? decision = slot == 1 ? round.CommandComparison?.Ex1 : round.CommandComparison?.Ex2;
        string comparison = decision is { SkillHasDamageEffect: true }
            ? "指令时试算\n" + FullPrediction(decision.SkillTotal, decision.SkillCanCritical,
                decision.SkillHitCount > 1 || decision.SkillTargets.Count > 1)
            : "";
        return WithContext(row, moment, comparison);
    }

    private static ForecastRow WithContext(ForecastRow row, string context, string detail = "") =>
        row with
        {
            Note = row.Note.Length == 0 ? context : $"{context} · {row.Note}",
            Detail = row.Detail + (detail.Length == 0 ? "" : "\n\n" + detail)
        };

    private static string NormalReading(BattleActionRecord action)
    {
        string label = action.LockedForecast is not null ? "普攻锁定值" : "原生普攻读数";
        string critical = action.Critical switch { true => " · 暴击", false => " · 未暴击", _ => "" };
        return $"{label} {I(action.NativeNormal)}{critical}";
    }

    private static string FormatActionTimeline(BattleRoundDisplay? round)
    {
        if (round is null) return "";

        var lines = new List<string>();
        if (round.Rumble.Length > 0 && !(round.Settlement is { Kind: "RUMBLE" } current &&
            current.Turn == round.Turn && (current.EnemyHpLoss != 0 || current.PlayerHpLoss != 0 ||
                current.EnemyRecorded > 0 || current.PlayerRecorded > 0))) lines.Add(round.Rumble);
        if (round.Settlement != null) lines.Add(round.Settlement.Describe());
        if (round.WaveResult.Length > 0) lines.Add(round.WaveResult);
        if (round.RaidLock.Length > 0 && !round.RaidEx.Contains(round.RaidLock, StringComparison.Ordinal))
            lines.Add("锁血 · " + round.RaidLock);
        if (round.RaidEx.Length > 0) lines.Add(round.RaidEx);
        if (round.RaidBreak.Length > 0) lines.Add(round.RaidBreak);
        AddRound("本轮行动", round.Wave, round.Turn, round.Actions);
        if (round.PreviousRound is { } previous)
            AddRound("上一轮行动", previous.Wave, previous.Turn, previous.Actions);
        return string.Join("\n", lines);

        void AddRound(string title, int wave, int turn, IReadOnlyList<BattleActionRecord> actions)
        {
            if (actions.Count == 0) return;
            if (lines.Count > 0) lines.Add("");
            lines.Add($"{title} · WAVE {wave} / CT {turn}");
            foreach (BattleActionRecord action in actions)
            {
                string ex = "未观察到选技";
                if (action.ExSlot is int slot)
                {
                    ClientActionPrediction? skill = slot == 1 ? action.BeforeExForecast?.Ex1 : action.BeforeExForecast?.Ex2;
                    string damageBasis = skill?.SkillHitOutcome is not null ? QueueDamageLabel : "";
                    string result = skill is null ? "施放前试算未取得" : skill.SkillHasDamageEffect
                        ? $"施放前{damageBasis}均值 {N((decimal)skill.SkillTotal.Expected)}"
                        : $"支援 · {skill.Skill.Name}" + (skill.SelfHpDamage is long hp ? $" · {FormatSelfHpDebit(hp)}" : "");
                    ex = $"EX{slot} 已选 · {result}";
                    if (skill is { SkillHasDamageEffect: true, SelfHpDamage: long debit })
                        ex += $" · {FormatSelfHpDebit(debit)}";
                    if (skill?.SkillHitOutcome is { } hitOutcome)
                        ex += $" · {FormatExHpOutcome(hitOutcome)}";
                    if (skill is { SkillHasDamageEffect: true, SkillCanCritical: true })
                    {
                        bool grouped = skill.SkillHitCount > 1 || skill.SkillTargets.Count > 1;
                        string nonCritical = grouped ? "全非暴" : "非暴";
                        string critical = grouped ? "全暴" : "暴击";
                        ex += $"\n    {nonCritical} {FormatDamageRange(skill.SkillTotal.NonCritical)} · {critical} {FormatDamageRange(skill.SkillTotal.Critical)}";
                    }
                }
                lines.Add($"{action.Order}. {DisplayName(action.Actor.Unit)} · {NormalReading(action)} · {ex}");
            }
        }
    }

    private void SetUnavailableForecasts(string reason) =>
        UpdateForecasts(UnavailableForecast("普攻", reason), UnavailableForecast("EX1", reason), UnavailableForecast("EX2", reason));

    private static ForecastRow UnavailableForecast(string label, string reason) =>
        new(label, "", "", "", "", reason, $"{label} · {reason}", Status: reason);

    private void UpdateForecasts(ForecastRow normal, ForecastRow ex1, ForecastRow ex2)
    {
        SetForecast(NormalForecast, normal);
        SetForecast(Ex1Forecast, ex1);
        SetForecast(Ex2Forecast, ex2);
        UpdateSelectedForecast();

        static void SetForecast(RadioButton control, ForecastRow row)
        {
            if (!Equals(control.Content, row)) control.Content = row;
        }
    }

    private void PredictionActionChanged(object sender, RoutedEventArgs e)
    {
        if (SelectedActionSummary is not null) UpdateSelectedForecast();
    }

    private void UpdateSelectedForecast()
    {
        RadioButton selected = NormalForecast.IsChecked == true ? NormalForecast :
            Ex1Forecast.IsChecked == true ? Ex1Forecast : Ex2Forecast;
        if (selected.Content is not ForecastRow row) return;
        SelectedMean.Text = row.Expected.Length == 0 ? "" : $"期望 {row.Expected}";
        SelectedActionSummary.Text = row.Summary;
        SelectedActionNote.Text = row.Note;
        PredictionDetail.Text = row.Detail;
    }

    private static ForecastRow FormatNormalPrediction(ComputedBattleView view, bool group)
    {
        if (view.Normal is not { } normal)
            return UnavailableForecast("普攻", view.NormalIssue);

        bool targetUsesPersonalHp = view.IsDefeatAttack &&
            view.Forecast?.Target?.NoteBattleMode == 5;
        string metric = view.IsDamageChallenge ? "计分伤害" :
            targetUsesPersonalHp ? "目标独立 HP 扣减" : "目标 HP 扣减";
        NormalHitPrediction? hit = normal.Outcome;
        ClientDamagePrediction shown = normal.DisplayedDamage(view.IsDamageChallenge);
        bool overkill = group && hit != null && view.Snapshot.BattleMode is >= 1 and <= 4 &&
            (hit.TargetRecordedDamage.NonCritical.Maximum > hit.TargetHpDamage.NonCritical.Maximum ||
             hit.TargetRecordedDamage.Critical.Maximum > hit.TargetHpDamage.Critical.Maximum);
        if (overkill) shown = hit!.TargetRecordedDamage;
        string basis = hit is null ? "屏障等处理前" : overkill ? "记录伤害" : metric;
        string detail = $"普攻 · {basis}\n{FullPrediction(shown)}";
        string note = "";
        if (hit is null)
        {
            note = $"{metric}未知 · {normal.OutcomeIssue}";
            detail += "\n" + note;
        }
        else
        {
            if (overkill)
                detail += $"\n目标 HP 扣减\n{FullPrediction(hit.TargetHpDamage)}";
            else if (targetUsesPersonalHp || view.Snapshot.BattleMode == 4 ||
                !view.IsDamageChallenge && !hit.TargetRecordedDamage.Equals(hit.TargetHpDamage))
                detail += $"\n队伍记录伤害\n{FullPrediction(hit.TargetRecordedDamage)}";
            if (hit.BlockedByBarrier)
            {
                note = targetUsesPersonalHp ? "队伍屏障挡住伤害包" : "目标屏障挡伤";
                detail += "\n" + note;
            }
            if (hit.BlockedByWeakGauge)
            {
                string weakBlock = targetUsesPersonalHp ? "Weak 护盾挡住队伍伤害包" : "Weak 护盾挡伤";
                if (hit.WeakGauge is { } weak)
                {
                    if (targetUsesPersonalHp) detail += "\n" + weakBlock;
                    string breakChance = weak.BreakProbability.ToString("0.####%", CultureInfo.InvariantCulture);
                    note = $"Weak 护盾削减期望 {N((decimal)weak.Reduction.Expected)} · 击破 {breakChance}";
                    detail += $"\nWeak 护盾 {I(weak.Value)}/{I(weak.Maximum)}\n预计削减\n{FullPrediction(weak.Reduction)}"
                        + $"\n预计剩余\n{FullPrediction(weak.Remaining)}\n击破概率 {breakChance}";
                }
                else
                {
                    note = "Weak 护盾削减待查";
                    detail += $"\n{weakBlock} · {hit.WeakGaugeIssue}";
                }
            }
            CounterForecast counter = hit.Counter;
            if (counter.Barrier is { } barrierReaction && counter.BarrierChance > 0)
                detail += $"\n反击屏障 · 触发 {counter.BarrierChance.ToString("0.####%", CultureInfo.InvariantCulture)} · 来源第 {barrierReaction.SourceLane + 1} 位 · 距行动 {barrierReaction.RemainingNotesBefore}→{barrierReaction.RemainingNotesAfter} 格";
            foreach (HitCounterForecast hitReaction in counter.Hits.Where(reaction => reaction.Chance > 0))
            {
                ClientHitCounterProjection reaction = hitReaction.Reaction;
                detail += $"\n受击反击 · 触发 {hitReaction.Chance.ToString("0.####%", CultureInfo.InvariantCulture)} · {CounterUses(reaction)}";
                detail += FormatCounterEffects(reaction, view.Snapshot.Calculation.CorrectionDivisor);
            }
            if (counter.Issue is { } counterIssue) detail += $"\n反击待查 · {counterIssue}";
            if (hit.ExpectedTargetHpHealing > 0) detail += $"\n目标 HP 恢复期望 {N((decimal)hit.ExpectedTargetHpHealing)}";
            if (hit.ExpectedAttackerHpDamage > 0)
            {
                bool attackerUsesPersonalHp = view.IsDefeatAttack &&
                    view.Forecast?.Actor.NoteBattleMode == 5;
                string reflectedHp = attackerUsesPersonalHp ? "攻击者独立 HP 反伤扣减" : "攻击方反伤扣血";
                detail += $"\n{reflectedHp}期望 {N((decimal)hit.ExpectedAttackerHpDamage)}";
            }
            if (!shown.Equals(normal.Incoming)) detail += $"\n屏障等处理前\n{FullPrediction(normal.Incoming)}";
        }
        if (view.Snapshot.SimulatedFirstCritical is int first && view.Panel?.Critical is > 0 and var chance && chance < view.Snapshot.Calculation.ProbabilityDivisor &&
            view.Snapshot.Sisters.Any(s => s.Gauge >= s.MaxGauge && s.Unit.SisterActiveSkills.Any(ClientSisterTriggers.IsFirstCriticalGrant)))
        {
            double mean = first == 0 ? shown.Critical.Mean : shown.NonCritical.Mean;
            shown = new ClientDamagePrediction(shown.NonCritical, shown.Critical, mean);
            detail += first == 0 ? "\n所选分支 · 普攻暴击触发支援" : "\n所选分支 · 普攻未暴击";
        }
        return DamageForecast("普攻", basis, shown, detail, note: note);
    }

    private static string CounterUses(ClientHitCounterProjection counter)
    {
        string effect = counter.EffectType switch { 705 => " · 前移", 300 => " · ATK 增加", _ => "" };
        return $"次数 {counter.UsesBefore}→{counter.UsesAfter}{effect}";
    }

    private static string FormatCounterEffects(ClientHitCounterProjection reaction, int divisor)
    {
        string detail = "";
        foreach (ClientHitCounterMovementProjection movement in reaction.Movements)
        {
            var branches = movement.Outcomes.GroupBy(outcome => outcome.Before).Select(group =>
            {
                int[] destinations = group.Select(outcome => outcome.After).ToArray();
                string after = destinations.Length switch
                {
                    1 => I(destinations[0]),
                    2 when destinations[1] == destinations[0] + 1 => $"{I(destinations[0])}～{I(destinations[1])}",
                    _ => $"({string.Join(" 或 ", destinations.Select(value => I(value)))})"
                };
                return $"{I(group.Key)}→{after}";
            });
            detail += $"\n第 {movement.Lane + 1} 位 · 距行动（反应前→反应后） {string.Join(" 或 ", branches)} 格";
        }
        if (reaction.AttackBuffs.Count > 0)
        {
            EffectSnapshot buff = reaction.AttackBuffs[0].Effect;
            string lanes = string.Join("、", reaction.AttackBuffs.Select(recipient => recipient.Lane + 1));
            detail += $"\n后续 ATK +{Percent(buff.SkillEffectValue, divisor)} · {buff.Time} CT · 第{lanes}位";
        }
        return detail;
    }

    private static string FormatAllyExCounter(BattleSnapshot snapshot, ClientAllyExCounterForecast? forecast)
    {
        if (forecast is null)
            return "";
        ActorSnapshot? source = snapshot.Players.FirstOrDefault(note => note.Lane == forecast.SourceLane && note.Unit.Id == forecast.SourceUnitId);
        string name = source is not null ? DisplayName(source.Unit) : $"单位 {forecast.SourceUnitId}";
        string detail = $"\n\n友方 EX 后反应试算 · 来源第 {forecast.SourceLane + 1} 位 {name}";
        if (forecast.IncludesSisterMove)
            detail += "\n前移起点为反应前格数，已计入 EX 前 Sister 前移";
        foreach (ClientHitCounterProjection counter in forecast.Counters)
        {
            detail += $"\n{CounterUses(counter)}";
            detail += FormatCounterEffects(counter, snapshot.Calculation.CorrectionDivisor);
        }
        if (forecast.Issue.Length > 0)
            detail += $"\n反应待查 · {forecast.Issue}";
        return detail;
    }

    private static ForecastRow FormatSkillPrediction(ComputedBattleView view, int slot, bool? statusHit)
    {
        ClientActionPrediction? action = slot == 1 ? view.Ex1 : view.Ex2;
        if (action is null)
        {
            string issue = slot == 1 ? view.Ex1Issue : view.Ex2Issue;
            if (issue.Length == 0) issue = view.NormalIssue.Length == 0 ? "技能预测尚未取得" : view.NormalIssue;
            if (view.Forecast is { Normal: not null, Target: not null } forecastAtCommand &&
                forecastAtCommand.Input.Scene == 9 && view.Panel != null)
            {
                var pair = ClientSkillSelection.SelectCurrentExSkills(forecastAtCommand.Actor);
                var support = slot == 1 ? pair.Ex1 : pair.Ex2;
                if (support is { Unlock: > 0 } && ClientActionPrediction.IsKnownSupportSkill(support))
                    return SupportRow(view, slot, support, "", "") with { Status = issue };
            }
            return UnavailableForecast($"EX{slot}", issue);
        }

        string label = SkillLabel(slot, action.Skill);
        string immediateRush = action.ImmediateRushSisterActivation is { } immediate
            ? $"\nEX 前 Sister {immediate.TriggeringSisterName} 追加 RUSH"
                + $"\nRUSH {immediate.TriggerRush} · Sister {immediate.ActivatedSisterName} 发动 · EX 起始 RUSH {immediate.ExStartRush}"
            : "";
        string allyExCounter = FormatAllyExCounter(view.Snapshot, action.AllyExCounter);
        if (!action.SkillHasDamageEffect)
            return SupportRow(view, slot, action.Skill, immediateRush, allyExCounter, action.SelfHpDamage);

        var sisterAlternatives = action.BeforeExSisterAlternatives;
        bool multiHit = action.SkillHitCount > 1 || sisterAlternatives.Any(branch => branch.SkillHitCount > 1);
        bool grouped = multiHit || action.SkillTargets.Count > 1;
        if (action.ConditionalTotals is { Count: > 0 } paths)
        {
            string Between(double low, double high) => GroupNumber(low) == GroupNumber(high)
                ? GroupNumber(low) : $"{GroupNumber(low)}–{GroupNumber(high)}";
            string band = Between(paths.Min(p => p.Expected), paths.Max(p => p.Expected));
            string plain = FormatDamageRange(paths.Min(p => p.NonCritical.Minimum), paths.Max(p => p.NonCritical.Maximum));
            string crit = FormatDamageRange(paths.Min(p => p.Critical.Minimum), paths.Max(p => p.Critical.Maximum));
            if (action.CravingBands is { } bands)
            {
                string levels = string.Join("\n", paths.Select((p, i) =>
                    $"渇望 Lv.{bands[i]} 起 · 期望 {GroupNumber(p.Expected)}"));
                return new ForecastRow(label, "渇望等级", band, plain, crit, "渇望等级",
                    $"{label} · {action.ConditionSummary}\n{levels}", NonCriticalScope: "全非暴", CriticalScope: "全暴");
            }
            string branchName = action.StatusDependent ? "异常命中分支" : "受击顺序分支";
            string description = action.StatusDependent
                ? $"异常未命中时的技能期望 {GroupNumber(paths[0].Expected)} · 命中时 {GroupNumber(paths[1].Expected)}" +
                  $"\n异常未命中\n{FullPrediction(paths[0], grouped: grouped)}\n异常命中\n{FullPrediction(paths[1], grouped: grouped)}"
                : $"各可行顺序的期望范围 {band}。顺序确认后按实际顺序收窄。";
            if (action.StatusDependent && statusHit is bool landed)
            {
                var result = action.DamageForStatus(landed);
                return DamageForecast(label, landed ? "异常命中" : "异常未中", result,
                    $"{label} · {action.ConditionSummary}\n{description}\n{FullPrediction(result, grouped: grouped)}",
                    grouped: grouped);
            }
            return new ForecastRow(label, branchName, band, plain, crit, branchName,
                $"{label} · {action.ConditionSummary}\n{description}",
                NonCriticalScope: "全非暴", CriticalScope: "全暴");
        }

        bool canCritical = action.SkillCanCritical;
        bool hasHitOutcome = action.SkillHitOutcome.HasValue;
        string basis = hasHitOutcome ? QueueDamageLabel :
            view.IsDefeatAttack ? "独立 HP 扣减合计" : view.IsDamageChallenge ? "计分伤害" : "伤害包合计";
        const string formulaScope = "所选目标";
        string hitFormula;
        if (action.NormalCriticalBranches is { } hp)
        {
            string basisText = action.NormalRushOnCritical ? "普攻仅暴击时增加 RUSH" : "普攻后按敌方剩余 HP 选择倍率";
            hitFormula = $"{basisText} · 施法 ATK {I(action.AttackAtExHit)}\n" +
                $"普攻未暴击（{1 - hp.Probability:P2}）· EX ×{action.SkillMultiplierAtHit:0.##}\n" +
                FullPrediction(hp.AfterNormal, canCritical, multiHit) + "\n" +
                $"普攻暴击（{hp.Probability:P2}）· EX ×{hp.CriticalNormalMultiplier:0.##}\n" +
                FullPrediction(hp.AfterCritical, canCritical, multiHit);
        }
        else if (sisterAlternatives.Count > 0)
        {
            bool hasSegmentBranches = sisterAlternatives.Any(branch => branch.RushSisterActivation.HasValue);
            string heading = hasSegmentBranches ? "EX 段间 Sister 分支" : "施放前 Sister 分支";
            // RUSH rolls can share every displayed casting condition. Add
            // their probability here only, leaving packet amounts separate.
            var grants = sisterAlternatives.GroupBy(b => new
            {
                b.SisterName, b.AttackAtExHit, b.AttackAfterCriticalSister, b.AttackAfterSecondCriticalSister,
                b.SkillMultiplierAtHit, b.SkillHitCount, b.CriticalMultiplierAtExHit, b.RushSisterActivation
            });
            hitFormula = heading + "\n" + string.Join("\n", grants.Select(group =>
            {
                var branch = group.Key;
                string trigger = branch.SisterName is { } name ? $"EX 前 Sister {name} 发动" : "EX 前 Sister 未发动";
                if (hasSegmentBranches)
                {
                    string segment = branch.RushSisterActivation is { } activation
                        ? $"第 {activation.AfterSegment} 段跨线触发 · Sister {activation.SisterName} 发动"
                        : "EX 伤害段内未触发 Sister";
                    trigger = branch.SisterName is null ? segment : $"{trigger} · {segment}";
                }
                string chance = group.Sum(b => b.Probability).ToString("0.####%", CultureInfo.InvariantCulture);
                string branchDetail = $"{trigger} {chance} · {formulaScope} {branch.SkillHitCount} 段";
                string branchAttack = CastAttack(branch.AttackAtExHit, branch.AttackAfterCriticalSister,
                    branch.AttackAfterSecondCriticalSister);
                if (!canCritical)
                    return branchDetail;
                string? segmentStats = FormatRushSegmentStats(branch.RushSisterActivation, branch.SkillHitCount,
                    branch.AttackAtExHit, branchAttack, branch.CriticalMultiplierAtExHit);
                return segmentStats is null
                    ? $"{branchDetail} ×{branch.SkillMultiplierAtHit:0.##} · 施法 ATK {branchAttack} · 暴伤 ×{branch.CriticalMultiplierAtExHit:0.##}"
                    : $"{branchDetail} ×{branch.SkillMultiplierAtHit:0.##}{segmentStats}";
            }));
        }
        else if (action.SkillHitCount <= 0)
        {
            hitFormula = "本次伤害段数 0";
        }
        else if (canCritical)
        {
            string multiplier = action.SkillMultiplierAtBonusRush is float bonus
                ? $"×{action.SkillMultiplierAtHit:0.##} / ×{bonus:0.##}（额外 RUSH）"
                : "×" + action.SkillMultiplierAtHit.ToString("0.##", CultureInfo.InvariantCulture);
            string effectNote = action.SkillDamageType switch
            {
                102 => " · 吸血攻击",
                123 => $" · 施放开始时练气 {view.Forecast!.Actor.Renki.GetValueOrDefault()}",
                113 or 114 => " · 过量治疗耗血追加伤害",
                _ => ""
            };
            string castAttack = CastAttack(action.AttackAtExHit, action.AttackAfterCriticalSister,
                action.AttackAfterSecondCriticalSister);
            string? segmentStats = FormatRushSegmentStats(action.RushSisterActivation, action.SkillHitCount,
                action.AttackAtExHit, castAttack, action.CriticalMultiplierAtExHit);
            hitFormula = segmentStats is null
                ? $"{formulaScope} {action.SkillHitCount} 段 {multiplier} · 施法 ATK {castAttack} · 暴击倍率 ×{action.CriticalMultiplierAtExHit:0.##}{effectNote}"
                : $"{formulaScope} {action.SkillHitCount} 段 {multiplier}{effectNote}{segmentStats}";
        }
        else if (action.SkillDamageType == 115)
        {
            hitFormula = $"{formulaScope} {action.SkillHitCount} 段固定伤害 · 不可暴击";
        }
        else
        {
            string targetHp = action.SkillDamageType is 103 or 106 ? "目标队伍最大 HP" : "目标队伍当前 HP";
            string timing = action.SkillDamageType is 105 or 106 ? " · 即时结算" : "";
            hitFormula = $"{formulaScope} · {targetHp} × {action.SkillMultiplierAtHit.ToString("0.##%", CultureInfo.InvariantCulture)}{timing} · 不可暴击";
        }

        var forecast = view.Forecast!;
        string targets = string.Join("\n", forecast.Input.Enemies
            .Where(enemy => action.SkillTargets.ContainsKey(enemy.Lane))
            .Select(enemy =>
            {
                ClientDamagePrediction target = action.SkillTargets[enemy.Lane];
                return $"{ActorLabel(enemy)}\n{FullPrediction(target, canCritical, multiHit)}";
            }));
        ClientDamagePrediction total = action.SkillTotal;
        string amountHeading = hasHitOutcome ? QueueDamageLabel + "\n" : "";
        string detail = $"{label} · {action.Skill.Name}{immediateRush}\n{hitFormula}\n{amountHeading}{FullPrediction(total, canCritical, grouped)}";
        string CastAttack(int initial, int? first, int? second)
        {
            if (first is not int boosted) return I(initial);
            if (second is int twice)
                return $"{initial}→{boosted}→{twice}（两位 Sister 依次在前两次暴击时发动，含当次命中）";
            var listeners = view.Forecast!.Input.Sisters.Where(s =>
                s.Unit.SisterActiveSkills.Any(ClientSisterTriggers.IsFirstCriticalGrant)).ToArray();
            if (listeners.Length == 1 && (!action.HasNormalPrediction || listeners[0].Gauge < listeners[0].MaxGauge))
                return $"{initial}→{boosted}（EX 首次暴击发动 Sister {Local(ClientSisterTriggers.SisterName(listeners[0]))}，含该次命中）";
            return $"{initial}→{boosted}（普攻或 EX 首次暴击发动 Sister，含该次命中）";
        }
        if (grouped && canCritical)
        {
            detail += "\n全非暴与全暴均为整招合计。各段或各目标可分别暴击，混合实伤可能落在两列之间。";
            if (action.SelectedHits is { } hits)
            {
                string heading = action.WeakGauge != null ? "所选目标逐段试算（按整招全非暴、全暴两种情况）"
                    : action.AttackAfterCriticalSister.HasValue || sisterAlternatives.Any(s => s.AttackAfterCriticalSister.HasValue)
                        ? "所选目标逐段伤害（非暴范围含此前暴击触发的增攻）"
                        : "所选目标逐段伤害";
                detail += "\n\n" + heading + "\n" + string.Join("\n", hits.Select((hit, index) =>
                    $"第 {index + 1} 段  非暴 {hit.NonCritical.Minimum:N0}～{hit.NonCritical.Maximum:N0}  暴击 {hit.Critical.Minimum:N0}～{hit.Critical.Maximum:N0}"));
            }
        }
        if (view.IsDefeatAttack && forecast.Target is { NoteBattleMode: 5 } personalTarget)
            detail += $"\n试算帧目标独立 HP {I(personalTarget.Hp)} / {I(personalTarget.MaxHp)}";
        else if (!view.IsDamageChallenge)
            detail += $"\n试算帧目标队伍剩余 HP {I(forecast.Input.EnemyTeam.Hp)} · 实际扣血按游戏结算";
        string note = action.NormalRushOnCritical ? "普攻暴击影响 RUSH · 展开查看两种结果"
            : action.NormalCriticalBranches.HasValue ? "普攻暴击影响 EX 倍率 · 展开查看两种结果"
            : sisterAlternatives.Count > 0 ? "均值含 Sister 发动概率" : "";
        if (action.WeakGauge != null && forecast.Input.EnemyTeam is
            { WeakGauge: { IsWarning: false } gauge, WeakHpState: { MinimumHp: > 0 } floor })
        {
            string state = gauge.IsBroken ? "BREAK 中" : "Weak 尚未开启";
            string lockInfo = $"{state} · 锁血线 {floor.MinimumHp:N0}";
            note = note.Length == 0 ? lockInfo : $"{note} · {lockInfo}";
            detail += $"\n\n{lockInfo} · 普攻、EX 与合击共享可扣血量";
        }
        else if (action.WeakGauge is { } weak)
        {
            string chance = weak.BreakProbability.ToString("0.####%", CultureInfo.InvariantCulture);
            if (note.Length > 0) note += " · ";
            note += $"Weak 削减均值 {N((decimal)weak.Reduction.Expected)} · 击破 {chance}";
            detail += $"\n\nWeak 护盾上限 {I(weak.Maximum)}\nEX 削减量\n{FullPrediction(weak.Reduction, canCritical, grouped)}"
                + $"\n预计剩余\n{FullPrediction(weak.Remaining, canCritical, grouped)}\nEX 击破概率 {chance}";
            if (weak.BreakEffectIssue is { Length: > 0 } issue)
            {
                note += " · 破盾效果待查";
                detail += $"\n破盾后效果待查 · {issue}";
            }
        }
        if (action.HitOutcomeIssue.Length > 0) detail += $"\n{action.HitOutcomeIssue}";
        if (action.SkillHitOutcome is { } hitOutcome)
        {
            string hpSummary = FormatExHpOutcome(hitOutcome);
            note = note.Length == 0 ? hpSummary : $"{note} · {hpSummary}";
            detail += $"\n\n敌方净扣 HP\n{FullPrediction(hitOutcome.TargetHpLoss, canCritical, grouped)}"
                + $"\n我方反伤扣 HP\n{FullPrediction(hitOutcome.AttackerHpLoss, canCritical, grouped)}";
        }
        if (action.SelfHpDamage is long debit)
        {
            string selfHp = FormatSelfHpDebit(debit);
            note = note.Length == 0 ? selfHp : $"{note} · {selfHp}";
            detail += "\n" + selfHp;
        }
        if (targets.Length > 0) detail += $"\n\n逐目标{(hasHitOutcome ? QueueDamageLabel : "")}\n{targets}";
        ForecastRow forecastRow = DamageForecast(label, basis, total, detail + allyExCounter, canCritical, grouped, note);
        return hasHitOutcome ? forecastRow with { Summary = $"{QueueDamageLabel} · {forecastRow.Summary}" } : forecastRow;
    }

    private static string FormatExHpOutcome(ClientExHitOutcomePrediction outcome)
        => $"敌方净扣 HP 均值 {N((decimal)outcome.TargetHpLoss.Expected)} · 我方反伤扣 HP 均值 {N((decimal)outcome.AttackerHpLoss.Expected)}";

    private static string? FormatRushSegmentStats(ClientRushSisterActivation? activation, int hitCount,
        int initialAttack, string castAttack, float initialCriticalMultiplier)
    {
        if (activation is not { } rush)
            return null;
        string opening = $"施法 ATK {castAttack} · 暴伤 ×{initialCriticalMultiplier:0.##}";
        static string Boosted(ClientRushSisterActivation item)
        {
            string combined = item.AttackAfterCriticalSister is int after ? $"（叠加首次暴击支援 {I(after)}）" : "";
            return $"施法 ATK {I(item.Attack)}{combined} · 暴伤 ×{item.CriticalMultiplier:0.##}";
        }
        if (rush.Later.Count > 0)
        {
            var lines = new List<string> { $"前 {rush.AfterSegment} 段 · {opening}" };
            foreach (var item in rush.Later.Prepend(rush))
                lines.Add(item.AfterSegment == hitCount
                    ? $"末段命中后 Sister {item.SisterName} 发动"
                    : $"第 {item.AfterSegment + 1} 段起 · Sister {item.SisterName} · {Boosted(item)}");
            return "\n" + string.Join("\n", lines);
        }
        string boosted = Boosted(rush);
        if (rush.TargetLane is int lane)
        {
            string detail = $"\n跨线段及之前 · {opening}"
                + $"\n第 {lane + 1} 位目标第 {rush.AfterSegment} 段跨线触发 · Sister {rush.SisterName}";
            if (rush.AfterSegment < hitCount)
                detail += $"\n该目标第 {rush.AfterSegment + 1} 段起 · {boosted}";
            if (rush.FollowingTargetLanes.Count > 0)
            {
                string seats = string.Join("、", rush.FollowingTargetLanes.Select(target => target + 1));
                detail += $"\n后续目标第 {seats} 位 · 各段 {boosted}";
            }
            return detail;
        }
        if (rush.AfterSegment == hitCount)
            return $"\n共 {hitCount} 段 · {opening}\n预计末段命中后 Sister {rush.SisterName} 发动，本次伤害按发动前计算";
        if (rush.AfterSegment > hitCount || rush.Attack == initialAttack && rush.CriticalMultiplier == initialCriticalMultiplier)
            return null;
        return $"\n前 {rush.AfterSegment} 段 · {opening}"
            + $"\n第 {rush.AfterSegment + 1} 段起 · Sister {rush.SisterName} · {boosted}";
    }

    private static string FormatSelfHpDebit(long debit) => $"自方 HP 扣减 {DamageNumber.Format(debit)}";

    private void OpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValue is not null) OpacityValue.Text = (e.NewValue * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
    }
    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (_interactive && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
    internal void SetLightTheme(bool enabled)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (enabled)
        {
            _pearlTheme ??= new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/{typeof(MainWindow).Assembly.GetName().Name};component/Pearl.xaml", UriKind.Absolute)
            };
            if (!dictionaries.Contains(_pearlTheme)) dictionaries.Add(_pearlTheme);
        }
        else if (_pearlTheme is not null)
        {
            dictionaries.Remove(_pearlTheme);
        }
    }

    internal void ChangeInteraction(string source)
    {
        _interactive = !_interactive;
        ApplyInteraction();
        LogWindowEvent("interaction", $"source={source};interactive={_interactive}");
    }

    internal void RequestClose(string source)
    {
        LogWindowEvent("window-close-request", $"source={source}");
        Close();
    }

    private void RedirectCapturedControlPress(object sender, MouseButtonEventArgs e)
    {
        // A ComboBox captures the outside mouse press before it can reach the owned control window.
        if (e.ChangedButton == MouseButton.Left &&
            _controls?.HandleCapturedPress(PointToScreen(e.GetPosition(this))) == true)
            e.Handled = true;
    }

    private void ApplyInteraction()
    {
        if (!_interactive)
        {
            CharacterChoice.IsDropDownOpen = false;
            TargetChoice.IsDropDownOpen = false;
        }
        _input?.SetInteractive(_interactive);
        _controls?.SetInteractive(_interactive);
        string hotkey = _input?.HasHotkey == true ? " · Ctrl+Alt+D 也可切换" : "";
        InteractionHint.Text = (_interactive ? "交互模式 · 可拖动标题栏" : "点击穿透 · 右上控制条可切换和关闭") + hotkey;
    }

    private void PositionControls()
    {
        if (_closing || _controls is null || !IsLoaded || WindowState == WindowState.Minimized) return;
        Point topLeft = ControlsAnchor.PointToScreen(new Point());
        Point bottomRight = ControlsAnchor.PointToScreen(new Point(ControlsAnchor.ActualWidth, ControlsAnchor.ActualHeight));
        OverlayInput.PositionControls(_controls, topLeft, bottomRight);
    }

    private static void LogWindowEvent(string name, string detail = "")
    {
        if (Application.Current is App) Diagnostics.Write(name, detail);
    }
    private static string FormatSkill(ActorSnapshot actor, int slot, SkillSnapshot? skill)
    {
        if (skill is null) return $"EX{slot} · 尚未取得";
        int cooldownIndex = slot - 1 + (skill.Id > 0 ? 2 : 0);
        int cooldown = actor.SkillCooldowns.ElementAtOrDefault(cooldownIndex);
        string cost = skill.Cost switch { 9999 => "全部 EX", < 0 => "未知", _ => I(skill.Cost) };
        string availability = actor.Unit.Skills.ElementAtOrDefault(slot - 1) is { Unlock: <= 0 } ? " · 未解锁" :
            cooldown > 0 ? $" · 冷却 {cooldown}" : "";
        return $"{SkillLabel(slot, skill)} · {skill.Name}  Lv.{skill.Level}  基础消耗 {cost}{availability}";
    }

    private static IEnumerable<string> SkillDescriptions((SkillSnapshot? Ex1, SkillSnapshot? Ex2) skills,
        IReadOnlyList<SisterSnapshot> sisters)
    {
        yield return FormatSkillDescription(1, skills.Ex1);
        yield return FormatSkillDescription(2, skills.Ex2);
        foreach (var sister in sisters)
        {
            string name = Local(ClientSisterTriggers.SisterName(sister));
            foreach (var active in sister.Unit.SisterActiveSkills)
                yield return Describe("主动", active);
            foreach (var support in sister.Unit.SisterSupportSkills)
                yield return Describe("支援", support);
            if (sister.GaugeIncreaseRules is { Count: > 0 } rules)
            {
                var gains = rules.GroupBy(r => r.Event).Select(group =>
                {
                    string action = group.Key switch
                    {
                        1 => "普攻", 2 => "EX", 3 => "合击", 4 => "对决获胜", 5 => "受伤",
                        _ => $"事件 {group.Key}"
                    };
                    return action + " +" + FormatRange(group.Sum(r => r.Minimum), group.Sum(r => r.MaximumGain()));
                });
                yield return $"Sister {name} · 量表增加\n" + string.Join(" · ", gains);
            }

            string Describe(string kind, SkillSnapshot skill)
            {
                string level = skill.Level > 0 ? $" Lv.{skill.Level}" : "";
                string description = EffectFormatting.PlainText(skill.Description).Trim();
                return $"Sister {name} · {kind} · {skill.Name}{level}\n{description}".TrimEnd();
            }
        }
    }

    private static string FormatSkillDescription(int slot, SkillSnapshot? skill)
    {
        string description = skill is null ? "" : EffectFormatting.PlainText(skill.Description).Trim();
        return $"{SkillLabel(slot, skill)}{(skill is null ? "" : $" · {skill.Name}")}\n{(description.Length == 0 ? "尚未取得说明" : description)}";
    }

    private static string SkillLabel(int slot, SkillSnapshot? skill) => $"EX{slot}{(skill is { Id: > 0 } ? "+" : "")}";
    private static string ActorLabel(ActorSnapshot actor) => $"{actor.Lane + 1} · {DisplayName(actor.Unit)}";
    private static string DisplayName(UnitParameters unit)
    {
        if (string.IsNullOrWhiteSpace(unit.UnitName))
            return string.IsNullOrWhiteSpace(unit.CharacterName) ? $"单位 {unit.Id}" : unit.CharacterName;
        return unit.UnitName.Contains(unit.CharacterName, StringComparison.Ordinal) ? unit.UnitName : $"{unit.UnitName} {unit.CharacterName}";
    }
    private static ForecastRow DamageForecast(
        string label, string basis, ClientDamagePrediction prediction, string detail,
        bool canCritical = true, bool grouped = false, string note = "")
    {
        ClientDamageBranch nonCritical = prediction.NonCritical;
        string range = FormatDamageRange(nonCritical);
        string expected = prediction.Expected >= 1000
            ? GroupNumber(prediction.Expected) : N((decimal)prediction.Expected);
        if (!canCritical)
        {
            string summary = nonCritical.Minimum == nonCritical.Maximum ? "不可暴击" : $"不可暴击 · 范围 {range}";
            return new ForecastRow(label, basis, expected, range, "—", summary, detail,
                Note: note, NonCriticalScope: "伤害", CriticalScope: "不可暴击");
        }

        string nonCriticalLabel = grouped ? "全非暴" : "非暴";
        return new ForecastRow(label, basis, expected, range, FormatDamageRange(prediction.Critical),
            $"{nonCriticalLabel}均值 {(nonCritical.Mean >= 1000 ? GroupNumber(nonCritical.Mean) : N((decimal)nonCritical.Mean))}", detail, Note: note,
            NonCriticalScope: grouped ? nonCriticalLabel : "", CriticalScope: grouped ? "全暴" : "");
    }

    private static string FormatDamageRange(ClientDamageBranch branch) =>
        FormatDamageRange(branch.Minimum, branch.Maximum);

    private static string FormatDamageRange(long minimum, long maximum)
    {
        if (minimum == maximum) return minimum.ToString("N0", CultureInfo.InvariantCulture);
        return $"{Edge(minimum, false)}–{Edge(maximum, true)}";

        static string Edge(long amount, bool upper)
        {
            if (amount < 100_000) return GroupNumber(amount);
            // Compact ranges must still contain both exact endpoints.
            decimal tick = amount >= 100_000_000 ? 1_000_000M : 100M;
            decimal units = amount / tick;
            return GroupNumber((double)((upper ? Math.Ceiling(units) : Math.Floor(units)) * tick));
        }
    }

    private static string FullPrediction(ClientDamagePrediction prediction, bool canCritical = true, bool grouped = false)
    {
        ClientDamageBranch nonCritical = prediction.NonCritical;
        if (!canCritical)
            return nonCritical.Minimum == nonCritical.Maximum ? $"完整伤害 {nonCritical.Minimum}" :
                $"完整期望值 {prediction.Expected:0.##}\n伤害范围 {nonCritical.Minimum}～{nonCritical.Maximum}";

        ClientDamageBranch critical = prediction.Critical;
        return $"完整期望值 {prediction.Expected:0.##}\n{(grouped ? "全非暴" : "非暴")} {nonCritical.Minimum}～{nonCritical.Maximum} · 均值 {nonCritical.Mean:0.##}\n" +
            $"{(grouped ? "全暴" : "暴击")} {critical.Minimum}～{critical.Maximum} · 均值 {critical.Mean:0.##}";
    }
    private static string FormatRange(int? min, int? max) => min.HasValue && max.HasValue ? min == max ? I(min.Value) : $"{min}～{max}" : "—";
    private static string I(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "—";
    private static string N(decimal value) => DamageNumber.Format(value);
    private static string Percent(int value, int fraction) => fraction > 0 ? (value * 100d / fraction).ToString("0.##", CultureInfo.InvariantCulture) + "%" : "—";
    private static string ProbabilityPercent(int value, int divisor)
        => divisor > 0 ? Percent(Math.Clamp(value, 0, divisor), divisor) : "—";
    private sealed record ChoiceLabel(string Label);
    private sealed record StatRow(string Name, string BaseValue, string CurrentValue);
    private sealed record ForecastRow(string Label, string Basis, string Expected, string NonCritical, string Critical,
        string Summary, string Detail, string Status = "", string Note = "", string NonCriticalScope = "", string CriticalScope = "",
        string Effects = "");
}






using System.Text.RegularExpressions;
using TKS.Network.Domain;
using TSKDetail.Core;
using static TSKDetail.GameReader.GameSkillCapture;

namespace TSKDetail.GameReader;

internal sealed partial class BattleFrameCapture
{
    private BattleStageSnapshot? stage;
    private BattleSnapshot? lastRoster;
    private bool resultPublished;

    private TeamTopSoloRaidView? formation;
    private (int Round, int Total, bool Challenge, float CurrentHp, float MaxHp)? selection;
    private float nextFormationCheck;

    internal void ObserveIdle()
    {
        float now = UnityEngine.Time.unscaledTime;
        if (now < nextFormationCheck) return;
        ObserveFormation(TKS.SceneManagement.SceneController.CurrentPresenter);
        if (nextFormationCheck <= now) nextFormationCheck = now + 0.5f;
    }

    // TeamTopPresenter transfers the current round to the battle. MaxRound and
    // IsChallengeStage stay on the formation screen. Read the game's existing
    // round label and slider, without issuing stage requests or starting a run.
    private void ObserveFormation(IPresenterModel? presenter)
    {
        if (presenter?.Presenter is not (Presenter.Quest or Presenter.Team)) return;
        float now = UnityEngine.Time.unscaledTime;
        if (now < nextFormationCheck) return;
        nextFormationCheck = now + 0.5f;
        if (!formation) formation = UnityEngine.Object.FindObjectOfType<TeamTopSoloRaidView>();
        if (!formation || !formation!.isActiveAndEnabled || formation.roundText?.text?.text is not string label)
            return;
        if (label.Contains('<')) label = Regex.Replace(label, "<[^>]+>", "");
        var match = Regex.Match(label, @"(\d+)\s*/\s*(\d+)");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int round) ||
            !int.TryParse(match.Groups[2].Value, out int total) || round <= 0 || total < round) return;
        if (formation.hpGauge is not { } hp || !hp || !formation.challengePhaseIcon) return;
        selection = (round, total, formation.challengePhaseIcon.activeSelf, hp.value, hp.maxValue);
    }

    private BattleStageSnapshot ReadStage(BattlePresenterElementsModel elements, BattleStartResultEntity data)
    {
        var info = new BattleStageSnapshot
        {
            QuestCategory = elements.QuestCategory, QuestId = elements.QuestID, StageId = elements.StageID,
            Round = elements.Round, IsMock = elements.IsMockBattle, IsArchive = elements.IsArchive,
            OpeningScores = ReadArray(data.wave_score_list, s => new RoundScoreSnapshot { Round = s.wave, Score = s.score }),
            Waves = ReadArray(data.wave_list, w => new BattleWaveSnapshot
            {
                Wave = w.wave, LimitTurn = w.limit_turn, IsBoss = w.is_boss != 0,
                Hp = w.enemy_team_hp, MaxHp = w.max_enemy_team_hp
            })
        };
        if (info.IsSoloRaid && selection is { } selected && selected.Round == info.Round &&
            info.Waves.Any(w => (float)w.Hp == selected.CurrentHp && (float)w.MaxHp == selected.MaxHp))
        {
            info.MaxRound = selected.Total;
            info.IsChallenge = selected.Challenge;
        }
        selection = null;
        formation = null;
        return info;
    }

    private BattleSnapshot? ReadFinalScore(DateTimeOffset at, bool force, out bool unchanged)
    {
        unchanged = resultPublished && !force;
        if (unchanged || lastRoster == null) return null;
        if (manager!.battleEndRepository?.result?.battle_result_data is not { } end)
        {
            unchanged = manager.scene == TSKBattleManager.BattleScene.Result;
            return null;
        }

        if (!stage!.IsSoloRaid && lastRoster.BattleMode is not (6 or 7)
            && end.wave_score_list is not { Length: > 0 } && end.score_detail is not { Length: > 0 }) return null;
        var score = new BattleScoreSnapshot
        {
            TotalDamage = end.total_damage, StageScore = end.stage_score, HighestScore = end.highest_score,
            IsNewRecord = end.is_highest_score != 0,
            Scores = ReadArray(end.wave_score_list, Round), BestScores = ReadArray(end.wave_high_score_list, Round),
            Details = ReadArray(end.score_detail, Detail), BestDetails = ReadArray(end.high_score_detail, Detail)
        };
        resultPublished = true;
        return lastRoster.AtResult(at, score);

        static RoundScoreSnapshot Round(BattleEndWaveScoreList row) => new()
        {
            Round = row.wave, Score = row.score, Details = ReadArray(row.score_detail, Detail)
        };

        static ScoreDetailSnapshot Detail(BattleEndScoreDetailEntity row) => new()
        {
            Type = row.condition_type, Value = row.condition_value, Points = row.point
        };
    }
}

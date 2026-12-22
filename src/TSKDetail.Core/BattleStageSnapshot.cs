namespace TSKDetail.Core;

public sealed class BattleStageSnapshot
{
    public int QuestCategory { get; set; }
    public int QuestId { get; set; }
    public int StageId { get; set; }
    public int Round { get; set; }
    public int? MaxRound { get; set; }
    public bool? IsChallenge { get; set; }
    public bool IsMock { get; set; }
    public bool IsArchive { get; set; }
    public bool IsSoloRaid => QuestCategory == 15;
    public RoundScoreSnapshot[] OpeningScores { get; set; } = Array.Empty<RoundScoreSnapshot>();
    public BattleWaveSnapshot[] Waves { get; set; } = Array.Empty<BattleWaveSnapshot>();

    // The end animation increments nowWave past the last real wave.
    public int ActiveWave(int nowWave, int scene) =>
        scene is 24 or 25 or 27 or 28 && Waves.Length > 0 ? Math.Min(nowWave, Waves[^1].Wave) : nowWave;
}

public sealed class BattleWaveSnapshot
{
    public int Wave { get; set; }
    public int LimitTurn { get; set; }
    public bool IsBoss { get; set; }
    public long Hp { get; set; }
    public long MaxHp { get; set; }
}

public sealed class BattleScoreSnapshot
{
    public long TotalDamage { get; set; }
    public int StageScore { get; set; }
    public int HighestScore { get; set; }
    public bool IsNewRecord { get; set; }
    public ScoreDetailSnapshot[] Details { get; set; } = Array.Empty<ScoreDetailSnapshot>();
    public ScoreDetailSnapshot[] BestDetails { get; set; } = Array.Empty<ScoreDetailSnapshot>();
    public RoundScoreSnapshot[] Scores { get; set; } = Array.Empty<RoundScoreSnapshot>();
    public RoundScoreSnapshot[] BestScores { get; set; } = Array.Empty<RoundScoreSnapshot>();
}

public sealed class RoundScoreSnapshot
{
    public int Round { get; set; }
    public int Score { get; set; }
    public ScoreDetailSnapshot[] Details { get; set; } = Array.Empty<ScoreDetailSnapshot>();
}

public sealed class ScoreDetailSnapshot
{
    public int Type { get; set; }
    public long Value { get; set; }
    public int Points { get; set; }
}

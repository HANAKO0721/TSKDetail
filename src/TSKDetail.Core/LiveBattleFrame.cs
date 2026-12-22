using System.Globalization;

namespace TSKDetail.Core;

/// <summary>A current battle observation from the local game reader. A null battle marks a menu or an unavailable frame.</summary>
public sealed class LiveBattleFrame
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public int ProcessId { get; set; }
    public string ClientVersion { get; set; } = "";
    public DateTimeOffset CapturedAt { get; set; }
    public BattleSnapshot? Battle { get; set; }
    public TimelineFrame? Timeline { get; set; }
    public bool Interrupted { get; set; }
    public string? Issue { get; set; }

    public string? Validate(int expectedProcessId, string? installedVersion)
    {
        if (SchemaVersion != CurrentSchemaVersion) return "游戏读取组件的数据格式需要更新";
        if (ProcessId != expectedProcessId || string.IsNullOrWhiteSpace(ClientVersion) ||
            installedVersion is not null && ClientVersion != installedVersion)
            return "游戏数据的进程或发行版本不符";
        if (Timeline is { } timeline)
        {
            if (Battle is not null || timeline.Notes is null || timeline.Notes.Any(n => n is null ||
                !float.IsFinite(n.Center) || !float.IsFinite(n.Top) || !float.IsFinite(n.Bottom)))
                return "时间线坐标无效";
            if (timeline.Portraits != null && timeline.Portraits.Any(p => p.Value?.Length != TimelineFrame.PortraitBytes))
                return "头像尺寸无效";
            return null;
        }
        if (Battle is not { } battle) return null;
        if (battle.GameProcessId != ProcessId || battle.ClientVersion != ClientVersion || battle.CapturedAt == default)
            return "战场帧的采集来源不符";
        if (battle.Players.Count == 0 || battle.Enemies.Count == 0 || battle.Calculation.ProbabilityDivisor <= 0 ||
            battle.Calculation.CorrectionDivisor <= 0 || battle.Calculation.RushCorrections.Count == 0 ||
            battle.Calculation.AttributeOffsets.Count == 0 || battle.Calculation.PlayerAbilityCompatibilities.Count == 0)
            return "当前帧缺少参战角色、目标或客户端计算参数";
        return null;
    }

    public static string PipeName(int processId) => "TSKDetail.Battle." + processId.ToString(CultureInfo.InvariantCulture);
}

// Coordinates use the entire game client area, top-left origin. Timer and icon position
// originate from the same frame, including while knockback is being animated.
public sealed class TimelineFrame
{
    public long BattleInstance { get; set; }
    public int Wave { get; set; }
    public const int PortraitSize = 48;
    public const int PortraitBytes = PortraitSize * PortraitSize * 4;
    public Dictionary<int, byte[]>? Portraits { get; set; }
    public TimelineNote[] Notes { get; set; } = Array.Empty<TimelineNote>();
}

public sealed class TimelineNote
{
    public bool Ally { get; set; }
    public int Lane { get; set; }
    public int UnitId { get; set; }
    public int Remaining { get; set; }
    public int Stun { get; set; }
    public float Center { get; set; }
    public float Top { get; set; }
    public float Bottom { get; set; }
}

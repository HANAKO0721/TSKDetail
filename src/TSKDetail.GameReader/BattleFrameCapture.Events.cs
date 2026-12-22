using TSKDetail.Core;
using static TSKDetail.GameReader.GameSkillCapture;

namespace TSKDetail.GameReader;

internal sealed partial class BattleFrameCapture
{
    private static BattleResultSnapshot? ReadResults()
    {
        // The game creates the result manager. A lazy singleton getter would create it in menus.
        var result = Singleton<TSKBattleResultManager>.instance;
        if (result is null) return null;
        return new BattleResultSnapshot
        {
            ActionCount = result.ActCount, UnisonCount = result.UnisonAttackCount,
            RumbleCount = result.RumbleAttackCount, RumbleWins = result.RumbleWinCount,
            ChargeCount = result.ChargeCount, BreakCount = result.BreakCount,
            SisterUses = result.SisterSkillCount, Overkill = result.OverKillDamage,
            Units = ReadArray(result.UnitData, u => u == null ? null : new UnitResultSnapshot
            {
                UnitId = u.unit_id, Ex1 = u.ex_1_count, Ex2 = u.ex_2_count,
                Unisons = u.unison_count, Damage = u.total_damage
            }),
            Waves = ReadList(result.BattleEndWaveData, w => new WaveResultSnapshot
            {
                EnemyHp = w.enemy_team_hp, Defeats = w.defeat_count, TotalDamage = w.total_damage, Turn = w.turn
            })
        };
    }

    private static Dictionary<int, int[]>? ReadResonance(TSKBattleTeam team)
    {
        var data = team.ResonanceAttributeList;
        if (data == null) return null;
        var result = new Dictionary<int, int[]>(data.Count);
        if (data.Count > 0)
            foreach (var entry in data)
                result.Add(entry.Key, ReadList(entry.Value, v => v));
        return result;
    }

    private static (int? Lane, int? Slots) ReadSelection(TSKBattleAttack attack)
    {
        var picker = attack.skillSelect;
        if (!picker || !picker!.battleNote) return default;
        int slots = 0;
        if (picker.ex1Root && picker.ex1Root.activeInHierarchy && picker.leftButton && picker.leftButton.interactable) slots |= 1;
        if (picker.ex2Root && picker.ex2Root.activeInHierarchy && picker.rightButton && picker.rightButton.interactable) slots |= 2;
        if (slots == 0) return default;
        return (picker.battleNote.LaneId, slots);
    }
}

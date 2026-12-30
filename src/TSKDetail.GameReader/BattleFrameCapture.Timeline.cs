using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TSKDetail.Core;
using UnityEngine;

namespace TSKDetail.GameReader;

internal sealed partial class BattleFrameCapture
{
    private TSKBattleMain? active;
    private DateTimeOffset refreshCommand;
    private readonly Il2CppStructArray<Vector3> corners = new(4);
    private readonly List<TimelineNote> notes = new(10);
    private TimelineFrame? previous;
    private readonly Dictionary<int, byte[]> portraits = new();
    private readonly Dictionary<int, nint> textures = new();
    private bool newPortrait;
    private readonly record struct ActionStamp(long Battle, int Wave, int Scene, int Turn, int Team, int Command,
        bool Selection, int Leader, int Target, int Arrivals, bool UsingEx, int Slot, bool CanSkill, int Order,
        int? Actor, int? Victim, int? PickerLane, int? Buttons, int? PlayerPackets, int? EnemyPackets,
        long PlayerHp, long EnemyHp, long PlayerShield, long EnemyShield, int PlayerEx, int EnemyEx,
        int PlayerStun, int EnemyStun, int Rush, int EnemyRush, int Defeats, long? Weak,
        bool? Warning, bool? PreBreak, bool? Broken);

    private ActionStamp lastAction;

    private ActionStamp ObserveAction(TSKBattleMain main)
    {
        var attack = main.battleAttack;
        var ally = main.playerTeam;
        var enemy = main.enemyTeam;
        var command = main.commandSelect;
        int scene = (int)main.scene;
        bool acting = scene is 10 or 11;
        var selection = acting && (int)main.attackTeam == 0 ? ReadSelection(attack) : default;
        var queue = attack.attackerList;
        var victim = acting ? attack.targetNote : null;
        var weak = enemy.WeakGauge;
        return new ActionStamp(battleInstance, main.nowWave, scene, main.turnCount, (int)main.attackTeam,
            (int)command.nowCommandType, command.isSelect,
            command.SelectLeaderIndex, command.SelectTargetIndex, main.arrivePlayerNoteList?._version ?? 0,
            attack.useExSkill, attack.useExSkillIndex, attack.canSkill, queue?._version ?? 0,
            queue is { Count: > 0 } ? queue[0]?.LaneId : null, victim ? victim!.LaneId : null, selection.Lane, selection.Slots,
            ally.addDamage?._version, enemy.addDamage?._version, ally.HP, enemy.HP,
            ally.BarrierSkill?.Value ?? 0, enemy.BarrierSkill?.Value ?? 0, ally.SkillGauge, enemy.SkillGauge,
            ally.StunGauge, enemy.StunGauge, attack.PlayerRushCount, attack.EnemyRushCount, enemy.DefeatCount,
            weak?.WeakGaugeValue, weak?.isWarning, weak?.isPreBreak, weak?.isBreak);
    }

    internal bool HasActionChange()
    {
        if (!active) return false;
        var main = active!;
        int scene = (int)main.scene;
        if (scene != lastAction.Scene) return true;
        return scene is >= 8 and <= 25 or >= 32 and <= 38 &&
            main.battleAttack && main.playerTeam && main.enemyTeam && main.commandSelect && lastAction != ObserveAction(main);
    }

    internal TimelineFrame? ReadTimeline(bool force)
    {
        var main = active;
        notes.Clear();
        newPortrait = false;
        if (previous?.BattleInstance != battleInstance)
        {
            portraits.Clear();
            textures.Clear();
        }
        int wave = 0;
        if (main && main!.timeLine && main.timeLine.isActive && main.timeLine.canvasGroup.alpha > 0
            && TKS.Popup.PopupController.GetPopupLength() == 0 && Screen.width > 0 && Screen.height > 0)
        {
            wave = main.nowWave;
            var players = main.activePlayerNotes;
            var enemies = main.activeEnemyNotes;
            for (int i = 0; i < players.Count; i++) Append(players[i], true);
            for (int i = 0; i < enemies.Count; i++) Append(enemies[i], false);
        }
        if (!force && !newPortrait && previous?.BattleInstance == battleInstance && previous.Wave == wave
            && previous.Notes.Length == notes.Count && !Changed(previous.Notes))
            return null;
        return previous = new TimelineFrame
        {
            BattleInstance = battleInstance, Wave = wave, Notes = notes.ToArray(),
            Portraits = (force || newPortrait) && portraits.Count > 0 ? new Dictionary<int, byte[]>(portraits) : null
        };
    }

    private bool Changed(TimelineNote[] last)
    {
        for (int i = 0; i < last.Length; i++)
        {
            var a = last[i];
            var b = notes[i];
            if (a.Lane != b.Lane || a.Ally != b.Ally || a.UnitId != b.UnitId || a.Remaining != b.Remaining ||
                a.Stun != b.Stun || a.Center != b.Center || a.Top != b.Top || a.Bottom != b.Bottom)
                return true;
        }
        return false;
    }

    private void Append(TSKBattleNote note, bool ally)
    {
        if (!note || note.isDead || note.isDefeat || !note.noteView) return;
        // The actual note, never the predicted shadow shown on hover.
        TSKBattleNoteView view = note.noteView;
        var face = view.notesFaceIcon;
        if (!face || !face.isActiveAndEnabled || view.group && view.group.alpha <= 0f) return;
        var canvas = face.canvas;
        if (!canvas) return;
        var root = canvas.rootCanvas;
        Camera camera = root.renderMode == RenderMode.ScreenSpaceOverlay ? null! : root.worldCamera;
        face.rectTransform.GetWorldCorners(corners);
        var a = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
        var b = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
        float x = (a.x + b.x) / (2f * Screen.width);
        float top = 1f - Math.Max(a.y, b.y) / Screen.height;
        float bottom = 1f - Math.Min(a.y, b.y) / Screen.height;
        if (x <= 0 || x >= 1 || bottom <= 0 || top >= 1 || top == bottom) return;
        notes.Add(new TimelineNote
        {
            Ally = ally, Lane = note.LaneId, UnitId = note.UnitData.Id, Remaining = note.noteCount,
            Stun = note.StunWT, Center = x, Top = top, Bottom = bottom
        });

        // Read one thumbnail per frame when joining a battle. Keep only raw BGRA in memory.
        if (!ally || newPortrait) return;
        var texture = face.texture;
        int unit = note.UnitData.Id;
        if (!texture || texture.width <= 1 || textures.TryGetValue(unit, out var id) && id == texture.Pointer) return;
        textures[unit] = texture.Pointer;
        portraits[unit] = ReadPortrait(texture, face.uvRect);
        newPortrait = true;
    }

    private static byte[] ReadPortrait(Texture texture, Rect uv)
    {
        const int size = TimelineFrame.PortraitSize;
        var saved = RenderTexture.active;
        var thumbnail = RenderTexture.GetTemporary(size, size, 0);
        Texture2D? readable = null;
        try
        {
            float span = Math.Min(Math.Abs(uv.width * texture.width), Math.Abs(uv.height * texture.height));
            var scale = new Vector2(span / texture.width, span / texture.height);
            var offset = new Vector2(uv.x + (uv.width - scale.x) / 2, uv.y + (uv.height - scale.y) / 2);
            Graphics.Blit(texture, thumbnail, scale, offset);
            RenderTexture.active = thumbnail;
            readable = new Texture2D(size, size, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
            var colors = readable.GetPixels32();
            var pixels = new byte[TimelineFrame.PortraitBytes];
            for (int i = 0; i < size * size; i++)
            {
                var color = colors[i];
                int j = ((size - i / size - 1) * size + i % size) * 4;
                pixels[j] = color.b; pixels[j + 1] = color.g;
                pixels[j + 2] = color.r; pixels[j + 3] = color.a;
            }
            return pixels;
        }
        finally
        {
            RenderTexture.active = saved;
            RenderTexture.ReleaseTemporary(thumbnail);
            if (readable) UnityEngine.Object.Destroy(readable);
        }
    }
}

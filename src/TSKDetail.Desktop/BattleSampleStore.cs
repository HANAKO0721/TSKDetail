using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using TSKDetail.Core;

namespace TSKDetail.Desktop;

internal readonly record struct BattleSampleStatus(int Characters, int Sisters, DateTimeOffset? SavedAt, string? Issue);

internal sealed class BattleSampleStore
{
    private const string CharacterPrefix = "character-";
    private const string SisterPrefix = "sister-";
    internal static readonly JsonSerializerOptions Json = SampleJson(includeProcess: false);
    internal static readonly JsonSerializerOptions LiveTargetJson = SampleJson(includeProcess: true);

    private static JsonSerializerOptions SampleJson(bool includeProcess) => new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                info =>
                {
                    if (!includeProcess && info.Type == typeof(BattleSnapshot) &&
                        info.Properties.FirstOrDefault(property => property.Name == nameof(BattleSnapshot.GameProcessId)) is { } pid)
                        pid.ShouldSerialize = static (_, _) => false;
                    if (info.Type == typeof(EffectSnapshot) &&
                        info.Properties.FirstOrDefault(property => property.Name == nameof(EffectSnapshot.InstanceAddress)) is { } addr)
                        addr.ShouldSerialize = static (_, _) => false;
                }
            }
        }
    };

    private readonly string _actionsDirectory;
    private readonly string _unitsDirectory;
    private readonly int _actionLimit;
    private readonly Dictionary<string, byte[]?> _unitDefinitions = new(StringComparer.Ordinal);
    private Queue<int>? _recentActions;
    private int? _lastWave;
    private ActionSample? _action;
    private DateTimeOffset? _savedAt;

    internal BattleSampleStore(string directory, int actionLimit = 120)
    {
        _actionsDirectory = Path.Combine(directory, "actions");
        _unitsDirectory = Path.Combine(directory, "units");
        _actionLimit = actionLimit;
    }

    internal BattleSampleStatus Status { get; private set; }

    internal static string? SaveLastObservation<T>(string directory, T value) => TryFileOperation(() =>
    {
        Directory.CreateDirectory(directory);
        WriteAtomically(Path.Combine(directory, "last-observation.json"), value);
    });

    internal void Observe(BattleSnapshot snapshot)
    {
        bool waiting = snapshot.Scene == 9 && snapshot.AttackTeam == 0;
        IReadOnlyList<int>? arrivals = snapshot.Command.ArrivalLanes;
        if (waiting && _action is { } previous && previous.Latest.Wave == snapshot.Wave && previous.Latest.Turn == snapshot.Turn)
        {
            if (arrivals is not { Count: > 0 }) return;
            if (previous.Latest.Command.ArrivalLanes!.SequenceEqual(arrivals))
            {
                previous.Latest = snapshot;
                return;
            }
        }

        string? finishingIssue = FinishAction();
        bool firstInWave = snapshot.Players.Count > 0 && _lastWave != snapshot.Wave;
        if (firstInWave) _lastWave = snapshot.Wave;
        if (waiting && arrivals is { Count: > 0 })
            _action = new ActionSample(snapshot);
        if (_action is not null || firstInWave)
            Save(snapshot, _action);
        if (finishingIssue is not null && Status.Issue is null)
            Status = Status with { Issue = finishingIssue };
    }

    internal void LeaveBattle()
    {
        FinishAction();
        _lastWave = null;
    }

    // A reconnect can resend the same ACT. Finish writing without losing its assigned slot.
    internal void FlushAction()
    {
        if (_action is { } action && (!ReferenceEquals(action.Latest, action.Saved) || Status.Issue is not null))
            Save(action.Latest, action);
    }

    private string? FinishAction()
    {
        if (_action is null) return null;
        FlushAction();
        _action = null;
        return Status.Issue;
    }

    private void Save(BattleSnapshot snapshot, ActionSample? action)
    {
        string? issue = TryFileOperation(Initialize);
        if (issue is null)
        {
            if (action is not null)
                issue = TryFileOperation(() => SaveAction(action));

            SaveUnits(snapshot.Players.Select(actor => actor.Unit), CharacterPrefix);
            SaveUnits(snapshot.Sisters.Select(sister => sister.Unit), SisterPrefix);
        }

        Status = new BattleSampleStatus(
            _unitDefinitions.Keys.Count(name => name.StartsWith(CharacterPrefix, StringComparison.Ordinal)),
            _unitDefinitions.Keys.Count(name => name.StartsWith(SisterPrefix, StringComparison.Ordinal)),
            _savedAt, issue);

        void SaveUnits(IEnumerable<UnitParameters> units, string prefix)
        {
            foreach (UnitParameters unit in units.Where(unit => unit.Id > 0).DistinctBy(unit => unit.Id))
            {
                string? unitIssue = TryFileOperation(() => SaveUnit(prefix, unit, snapshot));
                issue ??= unitIssue;
            }
        }
    }

    private void Initialize()
    {
        if (_recentActions is not null) return;
        Directory.CreateDirectory(_actionsDirectory);
        Directory.CreateDirectory(_unitsDirectory);
        var actions = Directory.EnumerateFiles(_actionsDirectory, "act-*.json")
            .Select(path => (Path: path, Slot: ParseActionSlot(Path.GetFileNameWithoutExtension(path))))
            .Where(file => file.Slot > 0 && file.Slot <= _actionLimit)
            .OrderBy(file => File.GetLastWriteTimeUtc(file.Path))
            .ThenBy(file => file.Slot)
            .Select(file => file.Slot);
        foreach (string path in Directory.EnumerateFiles(_unitsDirectory, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (IsUnitName(name, CharacterPrefix) || IsUnitName(name, SisterPrefix))
                _unitDefinitions.TryAdd(name, null);
        }

        _recentActions = new Queue<int>(actions);
    }

    private void SaveAction(ActionSample action)
    {
        if (ReferenceEquals(action.Saved, action.Latest)) return;

        Queue<int> recent = _recentActions!;
        bool full = recent.Count == _actionLimit;
        int slot = action.Slot ?? (full ? recent.Peek() : Enumerable.Range(1, _actionLimit).First(candidate => !recent.Contains(candidate)));
        WriteAtomically(Path.Combine(_actionsDirectory, ActionName(slot) + ".json"), action.Latest);
        if (action.Slot is null)
        {
            if (full) recent.Dequeue();
            recent.Enqueue(slot);
            action.Slot = slot;
        }
        action.Saved = action.Latest;
        _savedAt = DateTimeOffset.Now;
    }
    private void SaveUnit(string prefix, UnitParameters unit, BattleSnapshot snapshot)
    {
        string name = prefix + unit.Id.ToString(CultureInfo.InvariantCulture);
        string path = Path.Combine(_unitsDirectory, name + ".json");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(unit, Json);
        if (_unitDefinitions.TryGetValue(name, out byte[]? previous))
        {
            previous ??= ReadDefinition(path);
            if (previous is not null && previous.AsSpan().SequenceEqual(bytes))
            {
                _unitDefinitions[name] = previous;
                return;
            }
        }

        WriteAtomically(path, new UnitSample(unit, snapshot));
        _unitDefinitions[name] = bytes;
        _savedAt = DateTimeOffset.Now;
    }

    private static byte[]? ReadDefinition(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(nameof(UnitSample.Definition), out var definition)
                ? Encoding.UTF8.GetBytes(definition.GetRawText()) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteAtomically<T>(string path, T value)
    {
        // Both files are on the same volume. An interruption leaves the previous JSON intact.
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, ".sample-write.tmp");
        try
        {
            using (FileStream stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, value, Json);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryFileOperation(() => File.Delete(temporary));
            throw;
        }
    }

    private static string? TryFileOperation(Action operation)
    {
        try
        {
            operation();
            return null;
        }
        catch (UnauthorizedAccessException) { return "样本文件不可写或被占用"; }
        catch (IOException) { return "样本文件被占用或读写失败"; }
    }

    private static string ActionName(int slot) => "act-" + slot.ToString("D3", CultureInfo.InvariantCulture);
    private static int ParseActionSlot(string name)
        => name.StartsWith("act-", StringComparison.Ordinal) &&
           int.TryParse(name.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int slot) &&
           name == ActionName(slot) ? slot : 0;

    private static bool IsUnitName(string name, string prefix)
        => name.StartsWith(prefix, StringComparison.Ordinal) &&
           int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0 &&
           name == prefix + id.ToString(CultureInfo.InvariantCulture);

    private sealed class ActionSample
    {
        internal ActionSample(BattleSnapshot frame) => Latest = frame;
        internal BattleSnapshot Latest { get; set; }
        internal BattleSnapshot? Saved { get; set; }
        internal int? Slot { get; set; }
    }

    private sealed record UnitSample(UnitParameters Definition, BattleSnapshot Example);
}


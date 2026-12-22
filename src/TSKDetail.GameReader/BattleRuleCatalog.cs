using System.Reflection;
using System.Text.Json;
using TSKDetail.Core;

namespace TSKDetail.GameReader;

internal static class BattleRuleCatalog
{
    // Read the generated managed enum metadata once. No game method or skill is executed.
    // Only differing entries travel over the pipe. A release number alone is not a rule.
    internal static readonly BattleRuleChange[] Changes = Read();

    private static BattleRuleChange[] Read()
    {
        using var stream = typeof(BattleRuleCatalog).Assembly.GetManifestResourceStream("TSKDetail.BattleEnums.json")!;
        using var reference = JsonDocument.Parse(stream);
        Assembly runtime = typeof(TSKBattleSkillData).Assembly;
        var changes = new List<BattleRuleChange>();
        foreach (var group in reference.RootElement.GetProperty("Enums").EnumerateObject())
        {
            var type = runtime.GetType(group.Name.Replace('/', '+'));
            if (type == null || !type.IsEnum)
            {
                changes.Add(new BattleRuleChange { Group = group.Name, Name = "读取接口缺失" });
                continue;
            }
            var previous = group.Value.EnumerateObject().ToLookup(e => e.Value.GetInt32(), e => e.Name);
            foreach (string name in type.GetEnumNames())
            {
                int number = Convert.ToInt32(Enum.Parse(type, name));
                if (previous[number].Contains(name)) continue;
                changes.Add(new BattleRuleChange { Group = group.Name, Number = number, Name = name,
                    Previous = previous[number].FirstOrDefault() });
            }
        }
        return changes.ToArray();
    }
}

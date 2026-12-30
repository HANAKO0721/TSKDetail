namespace TSKDetail.Core;

public readonly struct ClientDamageInput
{
    public ClientDamageInput(
        int effectiveAttack,
        int criticalRate,
        int battleRateFraction,
        float attributeMultiplier,
        float criticalMultiplier,
        float actionMultiplier,
        float rushMultiplier,
        float downMultiplier)
    {
        EffectiveAttack = effectiveAttack;
        CriticalRate = criticalRate;
        BattleRateFraction = battleRateFraction;
        AttributeMultiplier = attributeMultiplier;
        CriticalMultiplier = criticalMultiplier;
        ActionMultiplier = actionMultiplier;
        RushMultiplier = rushMultiplier;
        DownMultiplier = downMultiplier;
    }

    public int EffectiveAttack { get; }
    public int CriticalRate { get; }
    public int BattleRateFraction { get; }
    public float AttributeMultiplier { get; }
    public float CriticalMultiplier { get; }
    public float ActionMultiplier { get; }
    public float RushMultiplier { get; }
    public float DownMultiplier { get; }
}

public readonly struct ClientDamageBranch
{
    public ClientDamageBranch(long minimum, long maximum, double mean)
    {
        Minimum = minimum;
        Maximum = maximum;
        Mean = mean;
    }

    public long Minimum { get; }
    public long Maximum { get; }
    public double Mean { get; }
}

public readonly struct ClientDamagePrediction
{
    public ClientDamagePrediction(ClientDamageBranch nonCritical, ClientDamageBranch critical, double expected)
    {
        NonCritical = nonCritical;
        Critical = critical;
        Expected = expected;
    }

    public ClientDamageBranch NonCritical { get; }
    public ClientDamageBranch Critical { get; }
    public double Expected { get; }

    internal ClientDamageBranch Reachable(int criticalRate, int divisor)
    {
        if (criticalRate <= 0) return NonCritical;
        if (criticalRate >= divisor) return Critical;
        return new ClientDamageBranch(Math.Min(NonCritical.Minimum, Critical.Minimum),
            Math.Max(NonCritical.Maximum, Critical.Maximum), Expected);
    }
}

public readonly struct ClientSkillHitSeries
{
    public ClientSkillHitSeries(int hitCount, float multiplier)
    {
        HitCount = hitCount;
        Multiplier = multiplier;
    }

    public int HitCount { get; }
    public float Multiplier { get; }
}
public static class ClientDamageFormula
{
    internal const int MaxFluctuationRoll = 100;

    // Independent target rolls share one team HP floor. Sort the two halves
    // once, then slide the cutoff left as each partial sum grows.
    internal static ClientDamageBranch ClipGroupAtFloor(List<long[]> lanes, long room)
    {
        long min = lanes.Sum(a => a.Min());
        if (min >= room) return new(room, room, room);
        long max = lanes.Sum(a => a.Max());
        if (max <= room) return new(min, max, lanes.Sum(a => a.Average()));

        int half = lanes.Count / 2;
        var left = SortedSums(0);
        var right = SortedSums(half);
        var last = lanes.Count % 2 == 0 ? new long[] { 0 } : lanes[^1];
        double rightTotal = 0;
        foreach (long value in right) rightTotal += value;
        double shortfall = 0;
        foreach (long tail in last)
        {
            int end = right.Length;
            double sum = rightTotal;
            for (int i = 0; i < left.Length && end > 0;)
            {
                long cut = room - tail - left[i];
                while (end > 0 && right[end - 1] >= cut) sum -= right[--end];
                int next = i + 1;
                while (next < left.Length && left[next] == left[i]) next++;
                shortfall += ((double)cut * end - sum) * (next - i);
                i = next;
            }
        }
        double count = (double)left.Length * right.Length * last.Length;
        return new(min, room, room - shortfall / count);

        long[] SortedSums(int start)
        {
            long[] sums = { 0 };
            for (int i = start; i < start + half; i++)
            {
                var values = lanes[i];
                var next = new long[sums.Length * values.Length];
                int n = 0;
                foreach (long prefix in sums)
                    foreach (long value in values) next[n++] = prefix + value;
                sums = next;
            }
            Array.Sort(sums);
            return sums;
        }
    }

    /// <summary>Predicts one hit whose post-roll damage modifiers are all identity.</summary>
    public static ClientDamagePrediction PredictUnmodifiedHit(ClientDamageInput input)
    {
        ValidateBattleRateFraction(input);
        ClientDamageBranch nonCritical = CalculateBranch(input, 1f);
        ClientDamageBranch critical = CalculateBranch(input, input.CriticalMultiplier);
        double criticalProbability =
            Math.Clamp(input.CriticalRate, 0, input.BattleRateFraction) / (double)input.BattleRateFraction;
        double expected = nonCritical.Mean * (1d - criticalProbability) + critical.Mean * criticalProbability;

        return new ClientDamagePrediction(nonCritical, critical, expected);
    }

    /// <summary>Evaluates a single roll before the defender's damage corrections.</summary>
    public static long CalculateRawHit(ClientDamageInput input, int fluctuationRoll, bool isCritical)
    {
        ValidateBattleRateFraction(input);
        if (fluctuationRoll < 0 || fluctuationRoll > MaxFluctuationRoll)
            throw new ArgumentOutOfRangeException(nameof(fluctuationRoll));

        return CalculateRawHit(input, fluctuationRoll, isCritical ? input.CriticalMultiplier : 1f);
    }

    /// <summary>Copies a skill effect and applies its battle-supplied equipment upgrades.</summary>
    public static SkillEffectDefinition PrepareSkillEffect(
        SkillEffectDefinition definition,
        int oneBasedSkillSlot,
        int oneBasedEffectIndex,
        IReadOnlyList<EffectSnapshot> actorActiveEffects)
    {
        var prepared = new SkillEffectDefinition
        {
            Id = definition.Id,
            Type = definition.Type,
            Values = (int[])definition.Values.Clone(),
            TimeType = definition.TimeType,
            Time = definition.Time,
            Target = definition.Target,
            TargetValues = (int[])definition.TargetValues.Clone(),
            Apply = definition.Apply,
            ApplyRate = definition.ApplyRate,
            ApplyValues = (int[])definition.ApplyValues.Clone()
        };

        foreach (EffectSnapshot effect in actorActiveEffects)
        {
            if (effect.Type != 900)
                continue;
            int[] upgrade = effect.Values;
            if (upgrade[0] != oneBasedSkillSlot || upgrade[1] != oneBasedEffectIndex)
                continue;

            int parameter = upgrade[2];
            int amount = upgrade[3];
            switch (parameter)
            {
                case >= 1 and <= 4:
                    prepared.Values[parameter - 1] += amount;
                    break;
                case 5:
                    prepared.ApplyRate += amount;
                    break;
                case 6:
                    prepared.Time += amount;
                    break;
                case 7:
                    prepared.Values[4] += amount;
                    break;
            }
        }

        return prepared;
    }
    /// <summary>Resolves the hit count and multiplier of a prepared damage effect.</summary>
    public static bool TryCalculateSkillHitSeries(
        SkillEffectDefinition effect,
        int beforeRushCount,
        int battleRateFraction,
        int extraMultiHits,
        out ClientSkillHitSeries series)
    {
        series = default;
        int requiredValues = effect.Type switch
        {
            100 => 1, // Attack
            101 => 2, // MultiAttack
            112 => 4, // AttackRushRate
            _ => 0
        };
        if (requiredValues == 0 || effect.Values.Length < requiredValues || battleRateFraction <= 0)
            return false;

        int hitCount = effect.Type == 101 ? effect.Values[1] + extraMultiHits : 1;
        float multiplier = BattleRate(effect.Values[0], battleRateFraction);
        if (effect.Type == 112)
        {
            float rushBonus = BattleRate(effect.Values[1], battleRateFraction) * beforeRushCount;
            float cap = BattleRate(effect.Values[3], battleRateFraction);
            multiplier += Math.Min(rushBonus, cap);
        }

        series = new ClientSkillHitSeries(hitCount, multiplier);
        return true;
    }
    private static ClientDamageBranch CalculateBranch(ClientDamageInput input, float criticalMultiplier)
    {
        long minimum = long.MaxValue;
        long maximum = long.MinValue;
        double sum = 0d;
        for (int roll = 0; roll <= MaxFluctuationRoll; roll++)
        {
            long damage = CalculateRawHit(input, roll, criticalMultiplier);
            minimum = Math.Min(minimum, damage);
            maximum = Math.Max(maximum, damage);
            sum += damage;
        }

        return new ClientDamageBranch(minimum, maximum, sum / (MaxFluctuationRoll + 1));
    }

    private static long CalculateRawHit(ClientDamageInput input, int fluctuationRoll, float criticalMultiplier)
    {
        float fluctuation = 1f + BattleRate(fluctuationRoll, input.BattleRateFraction);

        // Client 01.03.14, CaluculationNormalDamage at GameAssembly RVA E8ECF0.
        float damage = input.EffectiveAttack;
        damage *= input.AttributeMultiplier;
        damage *= criticalMultiplier;
        damage *= input.ActionMultiplier;
        damage *= input.RushMultiplier;
        damage *= fluctuation;
        damage *= input.DownMultiplier;
        return (long)Math.Ceiling(damage);
    }

    internal static float BattleRate(long value, int battleRateFraction)
    {
        if (battleRateFraction <= 0)
            throw new ArgumentOutOfRangeException(nameof(battleRateFraction));
        return (float)((double)value / battleRateFraction);
    }
    private static void ValidateBattleRateFraction(ClientDamageInput input)
    {
        if (input.BattleRateFraction <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Battle-rate fraction must be positive.");
    }
}

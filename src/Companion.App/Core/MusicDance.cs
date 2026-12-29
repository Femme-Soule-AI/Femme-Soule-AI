namespace Companion.Core;

/// <summary>
/// Танец под характер музыки: быстрый трек - активные позы и смена по тактам,
/// спокойный - плавнее и длиннее. Позы всегда держатся 6-10 секунд и не повторяются подряд.
/// </summary>
public static class MusicDance
{
    public const double MinPhaseSeconds = 6.0;
    public const double MaxPhaseSeconds = 10.0;

    public static readonly IReadOnlyList<string> Phases = new[] { "dance_b02", "dance_b01", "dance_a2" };

    /// <summary>«Мешок» поз под настроение трека (вес задаётся повторами).</summary>
    public static List<string> BuildBag(MusicProfile profile)
    {
        if (profile.IsFast)
            return new List<string> { "dance_b02", "dance_a2", "dance_b02", "dance_a2", "dance_b01" };

        if (profile.IsSlow)
            return new List<string> { "dance_b01", "dance_a2", "dance_b01", "dance_a2", "dance_b02" };

        return new List<string> { "dance_b02", "dance_b01", "dance_a2" };
    }

    /// <summary>Достаёт позу из мешка, не повторяя предыдущую подряд.</summary>
    public static string Pick(List<string> bag, string? current, MusicProfile profile, Random rng)
    {
        if (bag.Count == 0) bag.AddRange(BuildBag(profile));

        var candidates = new List<int>();
        for (var i = 0; i < bag.Count; i++)
        {
            if (!string.Equals(bag[i], current, StringComparison.OrdinalIgnoreCase))
                candidates.Add(i);
        }

        if (candidates.Count == 0)
        {
            bag.Clear();
            bag.AddRange(BuildBag(profile));
            for (var i = 0; i < bag.Count; i++)
            {
                if (!string.Equals(bag[i], current, StringComparison.OrdinalIgnoreCase))
                    candidates.Add(i);
            }
        }

        if (candidates.Count == 0)
        {
            // в мешке остались только одинаковые позы - берём любую, кроме текущей, из общего списка
            var fallback = Phases.FirstOrDefault(p => !string.Equals(p, current, StringComparison.OrdinalIgnoreCase)) ?? Phases[0];
            return fallback;
        }

        var index = candidates[rng.Next(candidates.Count)];
        var pick = bag[index];
        bag.RemoveAt(index);
        return pick;
    }

    /// <summary>
    /// Длительность позы: если темп известен - целое число тактов по 4 доли,
    /// укладывающееся в 6-10 секунд; иначе - случайно в тех же пределах.
    /// </summary>
    public static double PhaseSeconds(MusicProfile profile, Random rng)
    {
        if (profile.HasBeat && profile.Bpm >= 55 && profile.Bpm <= 200)
        {
            var bar = 4.0 * 60.0 / profile.Bpm;
            var target = profile.IsFast ? 7.4 : profile.IsSlow ? 8.8 : 8.0;
            var bars = Math.Max(1, (int)Math.Round(target / bar, MidpointRounding.AwayFromZero));
            var duration = bars * bar;

            while (duration > MaxPhaseSeconds && bars > 1)
            {
                bars--;
                duration = bars * bar;
            }

            while (duration < MinPhaseSeconds && bars < 64)
            {
                bars++;
                duration = bars * bar;
            }

            if (duration >= MinPhaseSeconds - 0.001 && duration <= MaxPhaseSeconds + 0.001)
                return Compat.Clamp(duration, MinPhaseSeconds, MaxPhaseSeconds);
        }

        return MinPhaseSeconds + rng.NextDouble() * (MaxPhaseSeconds - MinPhaseSeconds);
    }
}

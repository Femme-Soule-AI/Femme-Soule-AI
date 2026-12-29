namespace Companion.Core;

/// <summary>
/// Прогулка при высоком настроении: ей становится так хорошо, что она выходит из угла,
/// доходит до правого края экрана, проходит его до левого и возвращается обратно,
/// а потом встаёт на прежнее место. Порог и маршрут вынесены сюда, чтобы их можно было
/// проверить тестом без живого окна.
/// </summary>
public static class HappyWalk
{
    /// <summary>С какого настроения ей хочется гулять (шкала −1…+1).</summary>
    public const double MoodThreshold = 0.6;

    /// <summary>Скорость шага по рабочей области, DIP/с.</summary>
    public const double Speed = 150.0;

    /// <summary>Пауза на разворот у края экрана, с.</summary>
    public const double TurnPauseSeconds = 0.25;

    /// <summary>Отрезок короче этого не проходим - она уже на месте.</summary>
    public const double MinLegDistance = 1.0;

    /// <summary>Один отрезок прогулки по горизонтали: от From до To (координата Left окна).</summary>
    public readonly record struct Leg(double From, double To)
    {
        /// <summary>Направление шага: −1 - налево, +1 - направо.</summary>
        public int Direction => To < From ? -1 : 1;

        public double Distance => Math.Abs(To - From);

        public double DurationSeconds(double speed) => Distance / Math.Max(1.0, speed);

        /// <summary>Где должно быть окно через столько-то секунд после начала отрезка.</summary>
        public double LeftAt(double elapsedSeconds, double speed)
        {
            var duration = DurationSeconds(speed);
            if (duration <= 0) return To;

            var t = Compat.Clamp(elapsedSeconds / duration, 0.0, 1.0);
            return From + (To - From) * t;
        }
    }

    /// <summary>Пора ли идти гулять: настроение высокое, прогулки включены и она свободна.</summary>
    public static bool ShouldStart(double mood, bool moodEnabled, bool walkEnabled, bool canWalk) =>
        moodEnabled && walkEnabled && canWalk && mood >= MoodThreshold;

    /// <summary>
    /// Маршрут прогулки: дом → правый край → левый край → правый край → дом.
    /// Нулевые отрезки (она уже стоит у края или дома) пропускаются.
    /// </summary>
    public static List<Leg> BuildRoute(double homeLeft, double rightEdgeLeft, double leftEdgeLeft)
    {
        var legs = new List<Leg>();
        var from = homeLeft;

        foreach (var to in new[] { rightEdgeLeft, leftEdgeLeft, rightEdgeLeft, homeLeft })
        {
            if (Math.Abs(to - from) < MinLegDistance)
            {
                from = to;
                continue;
            }

            legs.Add(new Leg(from, to));
            from = to;
        }

        return legs;
    }
}

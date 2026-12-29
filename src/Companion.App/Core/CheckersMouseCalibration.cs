namespace Companion.Core;

/// <summary>Замер для калибровки: курсор мыши в экранных пикселях и где его увидела страница (CSS-пиксели).</summary>
public readonly record struct CheckersCalibrationSample(double ScreenX, double ScreenY, double CssX, double CssY);

/// <summary>
/// Пересчёт CSS-координат страницы в экранные пиксели по реальным замерам курсора:
/// X = OffsetX + ScaleX * CSSX, Y = OffsetY + ScaleY * CSSY. Учитывает масштаб Windows,
/// зум браузера и положение окна; чистая математика без WinAPI - легко проверяется тестами.
/// </summary>
public sealed record CheckersCalibrationMap(double OffsetX, double ScaleX, double OffsetY, double ScaleY)
{
    private const double MinCssSpread = 40;
    private const double MinScreenSpread = 20;
    private const double MaxResidualPx = 5.0;

    public double ToScreenX(double cssX) => OffsetX + ScaleX * cssX;

    public double ToScreenY(double cssY) => OffsetY + ScaleY * cssY;

    public (int X, int Y) ToScreen(double cssX, double cssY) =>
        ((int)Math.Round(ToScreenX(cssX)), (int)Math.Round(ToScreenY(cssY)));

    /// <summary>
    /// Подбирает линейную зависимость по двум и более замерам. Точки должны быть разнесены
    /// по обеим осям; выбросы и неправдоподобный масштаб отсеиваются по остатку и наклону.
    /// </summary>
    public static CheckersCalibrationMap? Fit(IReadOnlyList<CheckersCalibrationSample> samples, out double maxResidual)
    {
        maxResidual = double.PositiveInfinity;
        if (samples is null || samples.Count < 2) return null;

        double minCssX = double.PositiveInfinity, maxCssX = double.NegativeInfinity;
        double minCssY = double.PositiveInfinity, maxCssY = double.NegativeInfinity;
        double minScreenX = double.PositiveInfinity, maxScreenX = double.NegativeInfinity;
        double minScreenY = double.PositiveInfinity, maxScreenY = double.NegativeInfinity;

        foreach (var sample in samples)
        {
            if (!IsFinite(sample)) return null;
            minCssX = Math.Min(minCssX, sample.CssX);
            maxCssX = Math.Max(maxCssX, sample.CssX);
            minCssY = Math.Min(minCssY, sample.CssY);
            maxCssY = Math.Max(maxCssY, sample.CssY);
            minScreenX = Math.Min(minScreenX, sample.ScreenX);
            maxScreenX = Math.Max(maxScreenX, sample.ScreenX);
            minScreenY = Math.Min(minScreenY, sample.ScreenY);
            maxScreenY = Math.Max(maxScreenY, sample.ScreenY);
        }

        if (maxCssX - minCssX < MinCssSpread || maxCssY - minCssY < MinCssSpread) return null;
        if (maxScreenX - minScreenX < MinScreenSpread || maxScreenY - minScreenY < MinScreenSpread) return null;

        if (!TryFitAxis(samples, p => p.CssX, p => p.ScreenX, out var offsetX, out var scaleX) ||
            !TryFitAxis(samples, p => p.CssY, p => p.ScreenY, out var offsetY, out var scaleY))
            return null;

        if (!IsPlausibleScale(scaleX) || !IsPlausibleScale(scaleY)) return null;

        // масштаб по обеим осям должен совпадать (зум и DPI меняют его одинаково)
        var ratio = scaleX / scaleY;
        if (ratio < 0.6 || ratio > 1.65) return null;

        var map = new CheckersCalibrationMap(offsetX, scaleX, offsetY, scaleY);
        var residual = 0.0;
        foreach (var sample in samples)
        {
            var dx = map.ToScreenX(sample.CssX) - sample.ScreenX;
            var dy = map.ToScreenY(sample.CssY) - sample.ScreenY;
            residual = Math.Max(residual, Math.Sqrt(dx * dx + dy * dy));
        }

        maxResidual = residual;
        return residual <= MaxResidualPx ? map : null;
    }

    private static bool IsPlausibleScale(double scale) => Compat.IsFinite(scale) && scale is >= 0.2 and <= 10.0;

    private static bool IsFinite(CheckersCalibrationSample sample) =>
        Compat.IsFinite(sample.ScreenX) && Compat.IsFinite(sample.ScreenY) &&
        Compat.IsFinite(sample.CssX) && Compat.IsFinite(sample.CssY);

    private static bool TryFitAxis(
        IReadOnlyList<CheckersCalibrationSample> samples,
        Func<CheckersCalibrationSample, double> x,
        Func<CheckersCalibrationSample, double> y,
        out double offset,
        out double scale)
    {
        offset = 0;
        scale = 0;

        var n = samples.Count;
        double meanX = 0, meanY = 0;
        foreach (var sample in samples)
        {
            meanX += x(sample);
            meanY += y(sample);
        }

        meanX /= n;
        meanY /= n;

        double sxx = 0, sxy = 0;
        foreach (var sample in samples)
        {
            var dx = x(sample) - meanX;
            sxx += dx * dx;
            sxy += dx * (y(sample) - meanY);
        }

        if (sxx <= 1e-9) return false;

        scale = sxy / sxx;
        offset = meanY - scale * meanX;
        return Compat.IsFinite(scale) && Compat.IsFinite(offset);
    }
}

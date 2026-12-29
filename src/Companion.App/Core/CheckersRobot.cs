using System.Diagnostics;

namespace Companion.Core;

public enum CheckersTurnOutcome
{
    Moved,
    NoWindow,
    CalibrationFailed,
    GameChanged,
    Stuck,
    Cancelled,
    Error
}

/// <summary>Итог одного её хода: что получилось, какой ход сделан и состояние партии после него.</summary>
public sealed record CheckersTurnResult(CheckersTurnOutcome Outcome, CheckersView? View, string MoveText, string Detail)
{
    public bool IsFailure => Outcome is CheckersTurnOutcome.NoWindow or CheckersTurnOutcome.CalibrationFailed or
        CheckersTurnOutcome.Stuck or CheckersTurnOutcome.Error;
}

/// <summary>
/// «Руки» Фам для шашек. Сама выбирает ход (перебор в <see cref="CheckersAi"/>), находит окно
/// браузера с игрой, калибрует связь CSS-клеток с экранными пикселями по реальным движениям
/// курсора, плавно ведёт системную мышь к нужным клеткам и кликает, пока движок не подтвердит
/// ход. На время хода окно Companion становится прозрачным для мыши, чтобы не перехватывать
/// собственные клики. Работает в фоновом потоке; всё состояние меняет только через сервер игры.
/// </summary>
public sealed class CheckersRobot
{
    public const string WindowTitlePart = "Шашки с Фам";

    private const int AiTimeMs = 550;
    private const int BrowserWaitMs = 5000;
    private const int LayoutWaitMs = 5000;
    private const int MouseReportWaitMs = 1400;
    private const int ClickResponseMs = 1300;
    private const int ClickAttempts = 2;

    // точки калибровки в долях клиентской области браузера: под панелями браузера, но внутри страницы
    private static readonly (double X, double Y)[] CalibrationPoints =
    {
        (0.25, 0.45), (0.75, 0.45), (0.50, 0.78)
    };

    private readonly CheckersServer _server;
    private readonly IntPtr _companionWindow;
    private readonly Action<string>? _log;

    public CheckersRobot(CheckersServer server, IntPtr companionWindow, Action<string>? log = null)
    {
        _server = server;
        _companionWindow = companionWindow;
        _log = log;
    }

    /// <summary>Сделать один полный ход (включая серию взятий), если сейчас её очередь.</summary>
    public CheckersTurnResult PlayTurn(CancellationToken ct)
    {
        try
        {
            return PlayTurnCore(ct);
        }
        catch (OperationCanceledException)
        {
            return new CheckersTurnResult(CheckersTurnOutcome.Cancelled, SafeView(), "", "ход отменён");
        }
        catch (BrowserClosedException)
        {
            return new CheckersTurnResult(CheckersTurnOutcome.NoWindow, SafeView(), "",
                "окно браузера с шашками закрылось во время хода");
        }
        catch (Exception ex)
        {
            _log?.Invoke($"шашки: сбой робота: {ex.Message}");
            return new CheckersTurnResult(CheckersTurnOutcome.Error, SafeView(), "", ex.Message);
        }
    }

    private CheckersTurnResult PlayTurnCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var plannedView = _server.GetView();
        if (!CanPlay(plannedView))
            return GameChanged(plannedView, "её ход уже не актуален");

        var browser = WaitForBrowser(ct);
        if (browser == IntPtr.Zero)
            return new CheckersTurnResult(CheckersTurnOutcome.NoWindow, plannedView, "",
                $"окно «{WindowTitlePart}» не найдено в браузере");

        if (!CheckersInput.BringToFront(browser))
            _log?.Invoke("шашки: браузер не вышел на передний план, всё равно пробую играть");

        Thread.Sleep(90);

        var layout = WaitForLayout(ct);
        if (!IsValidLayout(layout))
            return new CheckersTurnResult(CheckersTurnOutcome.CalibrationFailed, _server.GetView(), "",
                "страница шашек не прислала раскладку доски");

        var rect = GetClientRect(browser);
        if (rect is null)
            return new CheckersTurnResult(CheckersTurnOutcome.CalibrationFailed, _server.GetView(), "",
                "не удалось определить размеры окна браузера");

        var plan = BuildPlan(plannedView);
        if (plan is null)
            return GameChanged(_server.GetView(), "движок не нашёл хода при её очереди");

        ct.ThrowIfCancellationRequested();

        long originalStyle = 0;
        var styleChanged = false;
        if (_companionWindow != IntPtr.Zero && CheckersInput.WindowExists(_companionWindow))
        {
            originalStyle = CheckersInput.GetExtendedStyle(_companionWindow);
            CheckersInput.SetExtendedStyle(_companionWindow, originalStyle | CheckersInput.WsExTransparent);
            styleChanged = true;
        }

        try
        {
            var map = Calibrate(browser, rect.Value, layout, ct, out var calibrationDetail);
            if (map is null)
            {
                _log?.Invoke($"шашки: калибровка мыши не удалась: {calibrationDetail}");
                return new CheckersTurnResult(CheckersTurnOutcome.CalibrationFailed, _server.GetView(), "",
                    calibrationDetail);
            }

            _log?.Invoke($"шашки: {calibrationDetail}");

            // пока думали и калибровались, человек мог сходить или нажать «Новая партия»
            var current = _server.GetView();
            if (!CanPlay(current) || current.GameNumber != plannedView.GameNumber ||
                current.Version != plannedView.Version)
                return GameChanged(current, "состояние партии изменилось до начала хода");

            if (!AreTargetsVisible(layout, plan.ClickSquares))
                return CalibrationFailed(current, plan.Text, "доска не помещается в видимой части страницы");

            var view = current;
            var clickIndex = 0;

            if (!plan.SkipFromClick)
            {
                if (view.Selected == plan.From && !view.InProgress)
                {
                    clickIndex = 1;
                }
                else
                {
                    var after = ClickSquare(view, plan.From, plan.ClickSquares[0], browser, rect.Value, layout, map, ct,
                        out var clickError);
                    if (after is null)
                        return Stuck(view, plan.Text, clickError);

                    if (after.GameNumber != view.GameNumber)
                        return GameChanged(after, "партия сменилась во время выбора шашки");

                    if (after.Status != CheckersStatus.Playing || after.InProgress || after.Selected != plan.From ||
                        after.Ply != view.Ply)
                        return Stuck(after, plan.Text,
                            $"после выбора {CheckersRules.SquareName(plan.From)} состояние не то: выбран {after.Selected}, бой {after.InProgress}");

                    view = after;
                    clickIndex = 1;
                }
            }
            else if (!view.InProgress || view.Selected != plan.From || view.Board[view.Selected] is null)
            {
                return GameChanged(view, "серия взятий прервалась до хода робота");
            }

            for (var stepIndex = 0; stepIndex < plan.Move.Steps.Count; stepIndex++)
            {
                ct.ThrowIfCancellationRequested();

                var step = plan.Move.Steps[stepIndex];
                var before = view;
                var squareIndex = clickIndex + stepIndex;
                if (squareIndex >= plan.ClickSquares.Count)
                    return Stuck(before, plan.Text, "в плане хода не хватило клеток для кликов");

                var after = ClickSquare(before, step.To, plan.ClickSquares[squareIndex], browser, rect.Value, layout, map,
                    ct, out var clickError);
                if (after is null)
                    return Stuck(before, plan.Text, clickError);

                if (after.GameNumber != before.GameNumber)
                    return GameChanged(after, "партия сменилась во время хода");

                var isLast = stepIndex == plan.Move.Steps.Count - 1;
                if (!isLast)
                {
                    if (!after.InProgress || after.Selected != step.To || after.Ply != before.Ply ||
                        after.Turn != plan.HerColor)
                        return Stuck(after, plan.Text,
                            $"после взятия {CheckersRules.SquareName(step.To)} бой не продолжился: выбран {after.Selected}, бой {after.InProgress}");
                }
                else
                {
                    if (after.InProgress || after.Selected != -1 || after.Ply != before.Ply + 1 ||
                        after.Turn == plan.HerColor)
                        return Stuck(after, plan.Text,
                            $"после хода {plan.Text} очередь не перешла: ход {after.Turn}, клетка {after.Selected}, бой {after.InProgress}");
                }

                view = after;
            }

            return new CheckersTurnResult(CheckersTurnOutcome.Moved, view, plan.Text,
                $"мой ход {plan.Text}; теперь ход {(view.Turn == view.HumanColor ? "милого" : "мой")}, партия: {view.Status}");
        }
        finally
        {
            if (styleChanged)
                CheckersInput.SetExtendedStyle(_companionWindow, originalStyle);
        }
    }

    private static bool CanPlay(CheckersView view) =>
        view.Status == CheckersStatus.Playing && view.SidesSet &&
        view.HumanColor.HasValue && view.HerColor.HasValue && view.Turn == view.HerColor.Value;

    private CheckersView SafeView()
    {
        try
        {
            return _server.GetView();
        }
        catch
        {
            return new CheckersView(0, 0, CheckersStatus.WaitingSides, false, null, null, CheckersColor.White,
                Array.Empty<CheckersPiece?>(), -1, false, Array.Empty<int>(), Array.Empty<int>(), "", 0, 0);
        }
    }

    private IntPtr WaitForBrowser(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var handle = CheckersInput.FindWindowByTitle(WindowTitlePart);
            if (handle != IntPtr.Zero) return handle;
            if (sw.ElapsedMilliseconds >= BrowserWaitMs) return IntPtr.Zero;
            Thread.Sleep(120);
        }
    }

    private CheckersLayout WaitForLayout(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var layout = _server.GetLayout();
            if (IsValidLayout(layout)) return layout;
            if (sw.ElapsedMilliseconds >= LayoutWaitMs) return layout;
            Thread.Sleep(120);
        }
    }

    private static bool IsValidLayout(CheckersLayout layout)
    {
        if (layout.Cells.Length != CheckersRules.Squares * 2 || layout.Width <= 0 || layout.Height <= 0) return false;
        for (var i = 0; i < layout.Cells.Length; i++)
        {
            if (!Compat.IsFinite(layout.Cells[i])) return false;
        }

        return true;
    }

    private static bool AreTargetsVisible(CheckersLayout layout, IReadOnlyList<int> squares)
    {
        foreach (var square in squares)
        {
            if (square < 0 || square >= CheckersRules.Squares) return false;
            var x = layout.Cells[square * 2];
            var y = layout.Cells[square * 2 + 1];
            if (x < 0 || y < 0 || x > layout.Width || y > layout.Height) return false;
        }

        return true;
    }

    private static TurnPlan? BuildPlan(CheckersView view)
    {
        if (view.HerColor is not { } her) return null;

        if (view.InProgress)
        {
            if (view.Selected < 0 || view.Selected >= CheckersRules.Squares ||
                view.Board[view.Selected] is null) return null;

            var continuation = CheckersAi.ChooseContinuation(view.Board, view.Selected, AiTimeMs);
            if (continuation is null || continuation.Steps.Count == 0) return null;

            var continuationClicks = new List<int>(continuation.Steps.Count);
            foreach (var step in continuation.Steps) continuationClicks.Add(step.To);

            return new TurnPlan(view.Selected, continuation, true, continuationClicks, her,
                FormatPath(view.Selected, continuation));
        }

        var move = CheckersAi.ChooseMove(view.Board, her, AiTimeMs);
        if (move is null || move.Steps.Count == 0) return null;

        var clicks = new List<int>(move.Steps.Count + 1) { move.From };
        foreach (var step in move.Steps) clicks.Add(step.To);

        return new TurnPlan(move.From, move, false, clicks, her, CheckersRules.DescribeMove(move));
    }

    private static string FormatPath(int from, CheckersMove move)
    {
        var parts = new List<string> { CheckersRules.SquareName(from) };
        foreach (var step in move.Steps) parts.Add(CheckersRules.SquareName(step.To));
        return string.Join(move.IsCapture ? ":" : "-", parts);
    }

    private CheckersCalibrationMap? Calibrate(
        IntPtr browser,
        ScreenRect rect,
        CheckersLayout layout,
        CancellationToken ct,
        out string detail)
    {
        detail = "";
        if (rect.Width < 360 || rect.Height < 320)
        {
            detail = "окно браузера слишком маленькое для доски";
            return null;
        }

        var samples = new List<CheckersCalibrationSample>(CalibrationPoints.Length);

        for (var i = 0; i < CalibrationPoints.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!CheckersInput.WindowExists(browser)) throw new BrowserClosedException();

            var (fx, fy) = CalibrationPoints[i];
            var targetX = Compat.Clamp(rect.Left + (int)Math.Round(rect.Width * fx), rect.Left + 2, rect.Right - 3);
            var targetY = Compat.Clamp(rect.Top + (int)Math.Round(rect.Height * fy), rect.Top + 2, rect.Bottom - 3);

            var seqBefore = _server.GetLastMouse().Seq;

            // если курсор уже стоит в этой точке, сдвинем его на пару пикселей,
            // иначе браузер не пришлёт mousemove и калибровать будет нечем
            if (CheckersInput.TryGetCursorPosition(out var nearX, out var nearY) &&
                Math.Abs(nearX - targetX) <= 2 && Math.Abs(nearY - targetY) <= 2)
            {
                CheckersInput.MoveCursor(targetX + 5, targetY);
                Thread.Sleep(30);
            }

            MoveCursorSmooth(targetX, targetY, ct);
            Thread.Sleep(80);

            var sw = Stopwatch.StartNew();
            var report = CheckersMouseReport.None;
            while (sw.ElapsedMilliseconds < MouseReportWaitMs)
            {
                ct.ThrowIfCancellationRequested();
                report = _server.GetLastMouse();
                if (report.Seq > seqBefore) break;
                Thread.Sleep(25);
            }

            if (report.Seq <= seqBefore)
            {
                detail = $"страница не прислала координаты мыши (точка {i + 1} из {CalibrationPoints.Length})";
                return null;
            }

            // гасим возможные промежуточные отчёты, накопившиеся за время движения:
            // ждём, пока номер отчёта перестанет расти, и берём последний
            var settleSw = Stopwatch.StartNew();
            long lastSeq = report.Seq;
            var quietSince = 0L;
            while (settleSw.ElapsedMilliseconds < 500)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(25);
                report = _server.GetLastMouse();
                if (report.Seq != lastSeq)
                {
                    lastSeq = report.Seq;
                    quietSince = settleSw.ElapsedMilliseconds;
                }
                else if (settleSw.ElapsedMilliseconds - quietSince >= 90)
                {
                    break;
                }
            }

            if (report.Seq <= seqBefore)
            {
                detail = $"пропал отчёт мыши (точка {i + 1})";
                return null;
            }

            if (report.X < -2 || report.Y < -2 || report.X > layout.Width + 2 || report.Y > layout.Height + 2)
            {
                detail = $"страница увидела мышь вне окна: {report.X:0.#},{report.Y:0.#}";
                return null;
            }

            var cursorX = targetX;
            var cursorY = targetY;
            if (CheckersInput.TryGetCursorPosition(out var actualX, out var actualY))
            {
                cursorX = actualX;
                cursorY = actualY;
            }

            if (Math.Abs(cursorX - targetX) > 2 || Math.Abs(cursorY - targetY) > 2)
            {
                detail = $"курсор не встал в точку калибровки: {cursorX},{cursorY} вместо {targetX},{targetY}";
                return null;
            }

            samples.Add(new CheckersCalibrationSample(cursorX, cursorY, report.X, report.Y));
        }

        var map = CheckersCalibrationMap.Fit(samples, out var residual);
        if (map is null)
        {
            var measured = string.Join("; ", samples.Select(s =>
                $"({s.ScreenX},{s.ScreenY})->({s.CssX:0.#},{s.CssY:0.#})"));
            detail = $"замеры не сошлись в линейную зависимость: {measured}";
            return null;
        }

        detail = $"калибровка мыши: {samples.Count} точки, масштаб {map.ScaleX:0.000}/{map.ScaleY:0.000}, " +
                 $"смещение {map.OffsetX:0.0}/{map.OffsetY:0.0}, остаток {residual:0.00} px";
        return map;
    }

    /// <summary>Клик по клетке с ожиданием, пока движок игры не увеличит версию состояния.</summary>
    private CheckersView? ClickSquare(
        CheckersView before,
        int square,
        int plannedSquare,
        IntPtr browser,
        ScreenRect rect,
        CheckersLayout layout,
        CheckersCalibrationMap map,
        CancellationToken ct,
        out string error)
    {
        error = "";

        for (var attempt = 0; attempt < ClickAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!CheckersInput.WindowExists(browser)) throw new BrowserClosedException();

            if (!CheckersInput.IsForeground(browser))
                CheckersInput.BringToFront(browser);

            if (!TryGetScreenPoint(square, layout, map, rect, out var x, out var y))
            {
                error = $"клетка {CheckersRules.SquareName(square)} вне доски или окна";
                return null;
            }

            MoveCursorSmooth(x, y, ct);
            Thread.Sleep(35);

            if (!CheckersInput.WindowExists(browser)) throw new BrowserClosedException();
            CheckersInput.LeftClick();

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ClickResponseMs)
            {
                ct.ThrowIfCancellationRequested();
                if (!CheckersInput.WindowExists(browser)) throw new BrowserClosedException();

                var after = _server.GetView();
                if (after.Version > before.Version) return after;
                Thread.Sleep(25);
            }

            _log?.Invoke(
                $"шашки: клик по {CheckersRules.SquareName(square)} не дошёл (попытка {attempt + 1} из {ClickAttempts}, клетка плана {plannedSquare})");
            Thread.Sleep(140);
        }

        error = $"клик по {CheckersRules.SquareName(square)} не дошёл до игры";
        return null;
    }

    private static bool TryGetScreenPoint(
        int square,
        CheckersLayout layout,
        CheckersCalibrationMap map,
        ScreenRect rect,
        out int x,
        out int y)
    {
        x = 0;
        y = 0;
        if (square < 0 || square >= CheckersRules.Squares) return false;

        var cssX = layout.Cells[square * 2];
        var cssY = layout.Cells[square * 2 + 1];
        if (cssX < 0 || cssY < 0 || cssX > layout.Width || cssY > layout.Height) return false;

        var (screenX, screenY) = map.ToScreen(cssX, cssY);
        if (screenX < rect.Left || screenX >= rect.Right || screenY < rect.Top || screenY >= rect.Bottom) return false;

        x = screenX;
        y = screenY;
        return true;
    }

    private static void MoveCursorSmooth(int targetX, int targetY, CancellationToken ct)
    {
        if (!CheckersInput.TryGetCursorPosition(out var startX, out var startY))
        {
            ct.ThrowIfCancellationRequested();
            CheckersInput.MoveCursor(targetX, targetY);
            return;
        }

        var dx = targetX - startX;
        var dy = targetY - startY;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        var steps = (int)Compat.Clamp(Math.Ceiling(distance / 45.0), 4, 16);

        for (var i = 1; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = (double)i / steps;
            t = t * t * (3 - 2 * t);
            CheckersInput.MoveCursor(
                (int)Math.Round(startX + dx * t),
                (int)Math.Round(startY + dy * t));
            if (i < steps) Thread.Sleep(14);
        }

        CheckersInput.MoveCursor(targetX, targetY);
    }

    private static ScreenRect? GetClientRect(IntPtr browser)
    {
        if (!CheckersInput.TryGetClientScreenRect(browser, out var left, out var top, out var width, out var height))
            return null;
        return new ScreenRect(left, top, width, height);
    }

    private static CheckersTurnResult GameChanged(CheckersView view, string detail) =>
        new(CheckersTurnOutcome.GameChanged, view, "", detail);

    private static CheckersTurnResult Stuck(CheckersView view, string moveText, string detail) =>
        new(CheckersTurnOutcome.Stuck, view, moveText, detail);

    private static CheckersTurnResult CalibrationFailed(CheckersView view, string moveText, string detail) =>
        new(CheckersTurnOutcome.CalibrationFailed, view, moveText, detail);

    private sealed class BrowserClosedException : Exception
    {
    }

    private sealed record TurnPlan(
        int From,
        CheckersMove Move,
        bool SkipFromClick,
        IReadOnlyList<int> ClickSquares,
        CheckersColor HerColor,
        string Text);

    private readonly record struct ScreenRect(int Left, int Top, int Width, int Height)
    {
        public int Right => Left + Width;
        public int Bottom => Top + Height;
    }
}

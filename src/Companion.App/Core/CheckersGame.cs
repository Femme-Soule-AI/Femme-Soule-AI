namespace Companion.Core;

public enum CheckersStatus
{
    WaitingSides,
    Playing,
    HumanWon,
    HerWon,
    Draw
}

/// <summary>Неизменяемый снимок партии для страницы в браузере и для «робота» с мышкой.</summary>
public sealed record CheckersView(
    int Version,
    int GameNumber,
    CheckersStatus Status,
    bool SidesSet,
    CheckersColor? HumanColor,
    CheckersColor? HerColor,
    CheckersColor Turn,
    CheckersPiece?[] Board,
    int Selected,
    bool InProgress,
    int[] Targets,
    int[] LastMove,
    string LastMoveText,
    int Ply,
    int QuietPlies)
{
    public bool Ongoing => Status == CheckersStatus.Playing;
}

/// <summary>
/// Одна партия в русские шашки: доска, выбор шашки, обязательный бой, очередь хода,
/// назначение сторон («я за белых, ты за чёрных») и результат. Без сети и UI - всё
/// состояние меняется через <see cref="Click"/> и <see cref="AssignHumanColor"/>.
/// </summary>
public sealed class CheckersGame
{
    private CheckersPiece?[] _board = CheckersRules.InitialBoard();
    private CheckersColor _turn = CheckersColor.White;
    private CheckersStatus _status = CheckersStatus.WaitingSides;
    private CheckersColor? _humanColor;
    private CheckersColor? _herColor;

    private int _selected = -1;
    private bool _inProgress;
    private bool _startedAsKing;
    private int _capturedInMove;
    private readonly List<int> _path = new();
    private int[] _lastMove = Array.Empty<int>();
    private string _lastMoveText = "";

    private int _ply;
    private int _quietPlies;
    private int _version = 1;
    private int _gameNumber;
    private List<CheckersMove>? _cachedMoves;

    public int Version => _version;
    public int GameNumber => _gameNumber;

    public bool SidesSet => _humanColor.HasValue && _herColor.HasValue;

    /// <summary>Назначить цвет человека до первого хода (или начать новую партию после окончания).</summary>
    public bool AssignHumanColor(CheckersColor human)
    {
        if (SidesSet && _status == CheckersStatus.Playing && (_ply > 0 || _inProgress || _selected >= 0))
            return false;

        _humanColor = human;
        _herColor = CheckersRules.Opponent(human);
        ResetBoard();
        return true;
    }

    /// <summary>Новая партия с теми же сторонами (кнопка «Новая партия» или команда).</summary>
    public void Reset() => ResetBoard();

    private void ResetBoard()
    {
        _board = CheckersRules.InitialBoard();
        _turn = CheckersColor.White;
        _status = SidesSet ? CheckersStatus.Playing : CheckersStatus.WaitingSides;
        _selected = -1;
        _inProgress = false;
        _startedAsKing = false;
        _capturedInMove = 0;
        _path.Clear();
        _lastMove = Array.Empty<int>();
        _lastMoveText = "";
        _ply = 0;
        _quietPlies = 0;
        _cachedMoves = null;
        _gameNumber++;
        _version++;
    }

    /// <summary>
    /// Клик по клетке. Возвращает true, если состояние изменилось (выбрана шашка,
    /// снято выделение или сделан шаг). Неверные клики молча игнорируются.
    /// </summary>
    public bool Click(int square)
    {
        if (_status != CheckersStatus.Playing) return false;
        if (square < 0 || square >= CheckersRules.Squares || !CheckersRules.IsDark(square)) return false;

        if (_inProgress) return HandleContinuationClick(square);

        var own = _board[square] is { } clicked && clicked.Color == _turn;

        if (_selected >= 0)
        {
            if (square == _selected)
            {
                _selected = -1;
                _path.Clear();
                _version++;
                return true;
            }

            var moves = LegalMoves();
            foreach (var move in moves)
            {
                if (move.From != _selected || move.Steps.Count == 0 || move.Steps[0].To != square) continue;

                var step = move.Steps[0];
                if (step.Captured < 0) ApplyQuietStep(step);
                else ApplyCaptureStep(step, _board[_selected]!.Value, firstStep: true);
                return true;
            }

            // клик по другой своей шашке, у которой есть ход, - переключаем выбор
            if (own && HasMoveFrom(moves, square))
            {
                Select(square);
                return true;
            }

            return false;
        }

        if (!own) return false;

        var legal = LegalMoves();
        if (!HasMoveFrom(legal, square)) return false;

        Select(square);
        return true;
    }

    public CheckersView GetView()
    {
        var targets = new List<int>();
        if (_status == CheckersStatus.Playing && _selected >= 0)
        {
            if (_inProgress)
            {
                if (_board[_selected] is { } moving)
                {
                    foreach (var jump in CheckersRules.GetImmediateJumps(_board, _selected, moving))
                        if (!targets.Contains(jump.To))
                            targets.Add(jump.To);
                }
            }
            else
            {
                foreach (var move in LegalMoves())
                {
                    if (move.From != _selected || move.Steps.Count == 0) continue;
                    if (!targets.Contains(move.Steps[0].To))
                        targets.Add(move.Steps[0].To);
                }
            }
        }

        return new CheckersView(
            _version,
            _gameNumber,
            _status,
            SidesSet,
            _humanColor,
            _herColor,
            _turn,
            (CheckersPiece?[])_board.Clone(),
            _selected,
            _inProgress,
            targets.ToArray(),
            (int[])_lastMove.Clone(),
            _lastMoveText,
            _ply,
            _quietPlies);
    }

    private List<CheckersMove> LegalMoves() =>
        _cachedMoves ??= CheckersRules.GenerateMoves(_board, _turn);

    private static bool HasMoveFrom(List<CheckersMove> moves, int from)
    {
        foreach (var move in moves)
            if (move.From == from)
                return true;
        return false;
    }

    private void Select(int square)
    {
        _selected = square;
        _inProgress = false;
        _startedAsKing = _board[square]?.King ?? false;
        _capturedInMove = 0;
        _path.Clear();
        _path.Add(square);
        _version++;
    }

    private bool HandleContinuationClick(int square)
    {
        if (_selected < 0 || _board[_selected] is not { } piece)
        {
            _inProgress = false;
            _selected = -1;
            _version++;
            return false;
        }

        foreach (var jump in CheckersRules.GetImmediateJumps(_board, _selected, piece))
        {
            if (jump.To != square) continue;
            ApplyCaptureStep(jump, piece, firstStep: false);
            return true;
        }

        // во время серии взятий нельзя переключаться на другую шашку или отменять выбор
        return false;
    }

    private void ApplyQuietStep(CheckersStep step)
    {
        var piece = _board[_selected]!.Value;
        _board = CheckersRules.ApplyMove(_board, new CheckersMove(_selected, new[] { step }));
        _path.Add(step.To);

        // ход простой шашкой (даже с превращением) или бой сбрасывает счётчик ничьей
        _quietPlies = _startedAsKing ? _quietPlies + 1 : 0;

        _selected = -1;
        _inProgress = false;
        FinalizeMove(0);
    }

    private void ApplyCaptureStep(CheckersStep step, CheckersPiece piece, bool firstStep)
    {
        var next = (CheckersPiece?[])_board.Clone();
        next[_selected] = null;
        next[step.Captured] = null;

        var promoted = piece.King || CheckersRules.Row(step.To) == CheckersRules.PromotionRow(piece.Color);
        var moved = new CheckersPiece(piece.Color, promoted);
        next[step.To] = moved;

        _board = next;
        _cachedMoves = null;
        _selected = step.To;
        _path.Add(step.To);
        _capturedInMove = firstStep ? 1 : _capturedInMove + 1;
        _quietPlies = 0;

        var further = CheckersRules.GetImmediateJumps(_board, _selected, moved);
        if (further.Count > 0)
        {
            _inProgress = true;
            _version++;
            return;
        }

        _inProgress = false;
        FinalizeMove(_capturedInMove);
    }

    private void FinalizeMove(int captures)
    {
        _lastMove = _path.ToArray();
        _lastMoveText = string.Join(
            captures > 0 ? ":" : "-",
            _lastMove.Select(CheckersRules.SquareName));

        _selected = -1;
        _inProgress = false;
        _path.Clear();
        _ply++;
        _turn = CheckersRules.Opponent(_turn);
        _cachedMoves = null;

        var moves = LegalMoves();
        if (moves.Count == 0)
        {
            var winner = CheckersRules.Opponent(_turn);
            _status = winner == _humanColor ? CheckersStatus.HumanWon : CheckersStatus.HerWon;
        }
        else if (_quietPlies >= CheckersRules.QuietDrawPlies)
        {
            _status = CheckersStatus.Draw;
        }

        _version++;
    }
}

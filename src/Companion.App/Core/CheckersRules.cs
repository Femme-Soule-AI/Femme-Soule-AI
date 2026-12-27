namespace Companion.Core;

public enum CheckersColor
{
    White,
    Black
}

/// <summary>Шашка на клетке: цвет и признак дамки.</summary>
public readonly record struct CheckersPiece(CheckersColor Color, bool King);

/// <summary>Один шаг хода: куда встаёт шашка и какую срубленную шашку убирает (-1 - тихий ход).</summary>
public sealed record CheckersStep(int To, int Captured);

/// <summary>Полный ход: откуда и последовательность шагов (у боя их может быть несколько).</summary>
public sealed record CheckersMove(int From, IReadOnlyList<CheckersStep> Steps)
{
    public bool IsCapture => Steps.Count > 0 && Steps[0].Captured >= 0;

    public int CapturedCount
    {
        get
        {
            var count = 0;
            foreach (var step in Steps)
                if (step.Captured >= 0)
                    count++;
            return count;
        }
    }

    /// <summary>Клетки, по которым надо кликнуть: откуда и куда после каждого шага.</summary>
    public int[] ClickPath()
    {
        var path = new int[Steps.Count + 1];
        path[0] = From;
        for (var i = 0; i < Steps.Count; i++)
            path[i + 1] = Steps[i].To;
        return path;
    }
}

/// <summary>
/// Правила русских шашек: 8×8, тёмные клетки, бой обязателен (вперёд и назад),
/// дамки ходят и бьют на любое расстояние, бой продолжается, пока у бьющей шашки
/// есть взятие; простая шашка, дошедшая до последней линии, становится дамкой.
/// Клетки нумеруются 0..63 сверху вниз, слева направо. Белые стартуют внизу и идут вверх.
/// </summary>
public static class CheckersRules
{
    public const int Size = 8;
    public const int Squares = 64;

    /// <summary>Столько полуходов без боя и без хода простой шашкой - ничья.</summary>
    public const int QuietDrawPlies = 80;

    public static bool IsDark(int square) => (((square >> 3) + (square & 7)) & 1) == 1;

    public static int Row(int square) => square >> 3;

    public static int Column(int square) => square & 7;

    public static int Index(int row, int column) => row * 8 + column;

    public static bool OnBoard(int row, int column) =>
        row >= 0 && row < Size && column >= 0 && column < Size;

    public static CheckersColor Opponent(CheckersColor color) =>
        color == CheckersColor.White ? CheckersColor.Black : CheckersColor.White;

    /// <summary>Последняя линия для шашек этого цвета (там они становятся дамками).</summary>
    public static int PromotionRow(CheckersColor color) =>
        color == CheckersColor.White ? 0 : 7;

    public static CheckersPiece?[] InitialBoard()
    {
        var board = new CheckersPiece?[Squares];
        for (var row = 0; row < Size; row++)
        {
            for (var col = 0; col < Size; col++)
            {
                var square = Index(row, col);
                if (!IsDark(square)) continue;

                if (row <= 2) board[square] = new CheckersPiece(CheckersColor.Black, false);
                else if (row >= 5) board[square] = new CheckersPiece(CheckersColor.White, false);
            }
        }

        return board;
    }

    /// <summary>Все допустимые ходы цвета: если есть бой - только ходы с боем.</summary>
    public static List<CheckersMove> GenerateMoves(CheckersPiece?[] board, CheckersColor color)
    {
        var captures = new List<CheckersMove>();
        for (var square = 0; square < Squares; square++)
        {
            if (board[square] is not { } piece || piece.Color != color) continue;
            ExploreCaptures(board, square, piece, new List<CheckersStep>(), captures, square);
        }

        if (captures.Count > 0) return captures;

        var quiet = new List<CheckersMove>();
        for (var square = 0; square < Squares; square++)
        {
            if (board[square] is not { } piece || piece.Color != color) continue;
            foreach (var step in GetQuietSteps(board, square, piece))
                quiet.Add(new CheckersMove(square, new[] { step }));
        }

        return quiet;
    }

    /// <summary>Продолжения боя для шашки, которая уже стоит на клетке from.</summary>
    public static List<CheckersMove> GenerateContinuations(CheckersPiece?[] board, int from)
    {
        var result = new List<CheckersMove>();
        if (from < 0 || from >= Squares || board[from] is not { } piece) return result;
        ExploreCaptures(board, from, piece, new List<CheckersStep>(), result, from);
        return result;
    }

    /// <summary>Непосредственные взятия (один прыжок) из клетки from.</summary>
    public static List<CheckersStep> GetImmediateJumps(CheckersPiece?[] board, int from, CheckersPiece piece)
    {
        var jumps = new List<CheckersStep>();
        var row = Row(from);
        var col = Column(from);

        if (!piece.King)
        {
            for (var dr = -1; dr <= 1; dr += 2)
            {
                for (var dc = -1; dc <= 1; dc += 2)
                {
                    var landRow = row + 2 * dr;
                    var landCol = col + 2 * dc;
                    if (!OnBoard(landRow, landCol)) continue;

                    var mid = board[Index(row + dr, col + dc)];
                    if (mid is { } captured && captured.Color != piece.Color &&
                        board[Index(landRow, landCol)] is null)
                    {
                        jumps.Add(new CheckersStep(Index(landRow, landCol), Index(row + dr, col + dc)));
                    }
                }
            }

            return jumps;
        }

        foreach (var (dr, dc) in AllDirections)
        {
            var r = row + dr;
            var c = col + dc;
            while (OnBoard(r, c) && board[Index(r, c)] is null)
            {
                r += dr;
                c += dc;
            }

            if (!OnBoard(r, c)) continue;

            var captured = board[Index(r, c)];
            if (captured is not { } enemy || enemy.Color == piece.Color) continue;

            var capturedSquare = Index(r, c);
            r += dr;
            c += dc;
            while (OnBoard(r, c) && board[Index(r, c)] is null)
            {
                jumps.Add(new CheckersStep(Index(r, c), capturedSquare));
                r += dr;
                c += dc;
            }
        }

        return jumps;
    }

    /// <summary>Применить ход целиком: снять срубленные шашки и превратить прошедшую в дамки.</summary>
    public static CheckersPiece?[] ApplyMove(CheckersPiece?[] board, CheckersMove move)
    {
        var next = (CheckersPiece?[])board.Clone();
        if (move.From < 0 || move.From >= Squares || next[move.From] is not { } piece) return next;

        var pos = move.From;
        next[pos] = null;

        foreach (var step in move.Steps)
        {
            if (step.To < 0 || step.To >= Squares) break;
            if (step.Captured >= 0 && step.Captured < Squares) next[step.Captured] = null;

            var promoted = piece.King || Row(step.To) == PromotionRow(piece.Color);
            piece = new CheckersPiece(piece.Color, promoted);
            next[step.To] = piece;
            pos = step.To;
        }

        return next;
    }

    private static readonly (int Row, int Col)[] AllDirections =
    {
        (-1, -1), (-1, 1), (1, -1), (1, 1)
    };

    private static IEnumerable<CheckersStep> GetQuietSteps(
        CheckersPiece?[] board, int from, CheckersPiece piece)
    {
        var row = Row(from);
        var col = Column(from);

        if (!piece.King)
        {
            var forward = piece.Color == CheckersColor.White ? -1 : 1;
            var toRow = row + forward;
            if (!OnBoard(toRow, 0)) yield break;

            for (var dc = -1; dc <= 1; dc += 2)
            {
                var toCol = col + dc;
                if (!OnBoard(toRow, toCol)) continue;

                var to = Index(toRow, toCol);
                if (board[to] is null) yield return new CheckersStep(to, -1);
            }

            yield break;
        }

        foreach (var (dr, dc) in AllDirections)
        {
            var r = row + dr;
            var c = col + dc;
            while (OnBoard(r, c))
            {
                var to = Index(r, c);
                if (board[to] is not null) break;

                yield return new CheckersStep(to, -1);
                r += dr;
                c += dc;
            }
        }
    }

    private static void ExploreCaptures(
        CheckersPiece?[] board,
        int position,
        CheckersPiece piece,
        List<CheckersStep> steps,
        List<CheckersMove> result,
        int origin)
    {
        var jumps = GetImmediateJumps(board, position, piece);
        if (jumps.Count == 0)
        {
            if (steps.Count > 0) result.Add(new CheckersMove(origin, steps.ToArray()));
            return;
        }

        foreach (var jump in jumps)
        {
            var next = (CheckersPiece?[])board.Clone();
            next[position] = null;
            next[jump.Captured] = null;

            var promoted = piece.King || Row(jump.To) == PromotionRow(piece.Color);
            var moved = new CheckersPiece(piece.Color, promoted);
            next[jump.To] = moved;

            steps.Add(jump);
            ExploreCaptures(next, jump.To, moved, steps, result, origin);
            steps.RemoveAt(steps.Count - 1);
        }
    }

    public static string SquareName(int square) =>
        square < 0 || square >= Squares
            ? "??"
            : $"{(char)('a' + Column(square))}{Size - Row(square)}";

    public static string DescribeMove(CheckersMove move)
    {
        var separator = move.IsCapture ? ":" : "-";
        var parts = new List<string> { SquareName(move.From) };
        foreach (var step in move.Steps) parts.Add(SquareName(step.To));
        return string.Join(separator, parts);
    }
}

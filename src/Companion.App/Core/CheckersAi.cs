using System.Diagnostics;

namespace Companion.Core;

/// <summary>
/// Небольшой движок для Фам: перебор с альфа-бета отсечением и оценкой материала
/// (шашки, дамки, продвижение, центр, защита последней линии). Думает в пределах
/// бюджета времени, чтобы не заставлять милого ждать.
/// </summary>
public static class CheckersAi
{
    public const int DefaultTimeMs = 650;

    private const int MateScore = 1_000_000;
    private const int Infinity = 10_000_000;

    private static readonly (int Row, int Col)[] Directions =
    {
        (-1, -1), (-1, 1), (1, -1), (1, 1)
    };

    public static CheckersMove? ChooseMove(CheckersPiece?[] board, CheckersColor color, int timeMs = DefaultTimeMs)
    {
        var moves = CheckersRules.GenerateMoves(board, color);
        if (moves.Count == 0) return null;
        if (moves.Count == 1) return moves[0];
        return ChooseFromMoves(board, color, moves, timeMs);
    }

    /// <summary>Выбор продолжения серии взятий для уже выбранной шашки на клетке from.</summary>
    public static CheckersMove? ChooseContinuation(CheckersPiece?[] board, int from, int timeMs = DefaultTimeMs)
    {
        if (from < 0 || from >= CheckersRules.Squares || board[from] is not { } piece) return null;

        var moves = CheckersRules.GenerateContinuations(board, from);
        if (moves.Count == 0) return null;
        if (moves.Count == 1) return moves[0];
        return ChooseFromMoves(board, piece.Color, moves, timeMs);
    }

    private static CheckersMove ChooseFromMoves(
        CheckersPiece?[] board,
        CheckersColor color,
        List<CheckersMove> moves,
        int timeMs)
    {
        timeMs = Compat.Clamp(timeMs, 30, 5000);
        var ordered = OrderMoves(board, color, moves);
        var best = ordered[0];
        var ctx = new SearchContext(timeMs);

        try
        {
            for (var depth = 1; depth <= 8; depth++)
            {
                if (ctx.Sw.ElapsedMilliseconds >= timeMs) break;

                var (candidate, score) = SearchRoot(board, color, ordered, depth, ctx);
                best = candidate;

                if (Math.Abs(score) >= MateScore - 1000) break;

                // лучший ход предыдущей итерации - первым при следующей
                ordered.Remove(best);
                ordered.Insert(0, best);
            }
        }
        catch (SearchTimeout)
        {
            // время вышло - остаётся лучший из полностью досчитанных уровней
        }

        return best;
    }

    private static (CheckersMove Move, int Score) SearchRoot(
        CheckersPiece?[] board,
        CheckersColor color,
        List<CheckersMove> moves,
        int depth,
        SearchContext ctx)
    {
        var alpha = -Infinity;
        var bestScore = -Infinity;
        CheckersMove? best = null;

        foreach (var move in moves)
        {
            if (ctx.Sw.ElapsedMilliseconds >= ctx.BudgetMs) throw new SearchTimeout();

            var next = CheckersRules.ApplyMove(board, move);
            var score = -Search(next, CheckersRules.Opponent(color), depth - 1, -Infinity, -alpha, 1, ctx);

            if (score > bestScore)
            {
                bestScore = score;
                best = move;
            }

            if (score > alpha) alpha = score;
        }

        return (best ?? moves[0], bestScore);
    }

    private static int Search(
        CheckersPiece?[] board,
        CheckersColor color,
        int depth,
        int alpha,
        int beta,
        int ply,
        SearchContext ctx)
    {
        ctx.Nodes++;
        if ((ctx.Nodes & 63) == 0 && ctx.Sw.ElapsedMilliseconds >= ctx.BudgetMs)
            throw new SearchTimeout();

        var moves = CheckersRules.GenerateMoves(board, color);
        if (moves.Count == 0) return -MateScore + ply;
        if (depth <= 0) return Evaluate(board, color);

        var ordered = OrderMoves(board, color, moves);
        var best = -Infinity;

        foreach (var move in ordered)
        {
            var next = CheckersRules.ApplyMove(board, move);
            var score = -Search(next, CheckersRules.Opponent(color), depth - 1, -beta, -alpha, ply + 1, ctx);

            if (score > best) best = score;
            if (best > alpha) alpha = best;
            if (alpha >= beta) break;
        }

        return best;
    }

    private static List<CheckersMove> OrderMoves(
        CheckersPiece?[] board,
        CheckersColor color,
        List<CheckersMove> moves)
    {
        var ordered = new List<CheckersMove>(moves);
        ordered.Sort((a, b) => MoveOrderScore(board, color, b).CompareTo(MoveOrderScore(board, color, a)));
        return ordered;
    }

    private static int MoveOrderScore(CheckersPiece?[] board, CheckersColor color, CheckersMove move)
    {
        var score = move.CapturedCount * 1000;
        if (move.Steps.Count == 0) return score;

        var last = move.Steps[^1].To;
        if (board[move.From] is { King: false } && CheckersRules.Row(last) == CheckersRules.PromotionRow(color))
            score += 500;

        var middle = last - 4;
        score += 8 - Math.Abs((int)(middle >> 3) - 3) - Math.Abs((int)(middle & 7) - 3);
        return score;
    }

    private static int Evaluate(CheckersPiece?[] board, CheckersColor side)
    {
        var white = 0;

        for (var square = 0; square < CheckersRules.Squares; square++)
        {
            if (board[square] is not { } piece) continue;

            var row = CheckersRules.Row(square);
            var col = CheckersRules.Column(square);
            int value;

            if (!piece.King)
            {
                value = 100;
                var progress = piece.Color == CheckersColor.White ? 6 - row : row - 1;
                if (progress > 0) value += progress * 4;
                if (col >= 2 && col <= 5) value += 4;

                // шашка на своей последней линии прикрывает превращение соперника
                if ((piece.Color == CheckersColor.White && row == 7) ||
                    (piece.Color == CheckersColor.Black && row == 0))
                    value += 6;
            }
            else
            {
                value = 330;
                if (row >= 2 && row <= 5 && col >= 2 && col <= 5) value += 12;
                if (row == 0 || row == 7 || col == 0 || col == 7) value -= 4;
            }

            white += piece.Color == CheckersColor.White ? value : -value;
        }

        return side == CheckersColor.White ? white : -white;
    }

    private sealed class SearchContext
    {
        public SearchContext(int budgetMs)
        {
            BudgetMs = budgetMs;
            Sw = Stopwatch.StartNew();
        }

        public int BudgetMs { get; }
        public Stopwatch Sw { get; }
        public int Nodes { get; set; }
    }

    private sealed class SearchTimeout : Exception
    {
    }
}

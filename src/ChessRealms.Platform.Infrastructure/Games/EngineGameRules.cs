using System.Globalization;

using ChessRealms.Engine;
using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Infrastructure.Games;

internal sealed class EngineGameRules : IGameRules
{
    public GamePosition StartingPosition() => ReadPosition(new ChessGame());

    public int CountMoves(string rulesRecord) => GameRecord.Deserialize(rulesRecord).Moves.Count;

    public GameMoveList ReadMoves(string rulesRecord, bool includeLegalMoves)
    {
        ChessGame game = ChessGame.FromRecordJson(rulesRecord);
        GameRecord record = game.ExportRecord();
        string[] legalMoves = includeLegalMoves ? game.GetLegalMoves().Select(move => move.ToString()).ToArray() : [];
        DrawClaim available = includeLegalMoves ? game.AvailableDrawClaims : DrawClaim.None;
        List<DrawClaimReason> drawClaims = [];
        if ((available & DrawClaim.ThreefoldRepetition) != 0)
        {
            drawClaims.Add(DrawClaimReason.ThreefoldRepetition);
        }
        if ((available & DrawClaim.FiftyMoveRule) != 0)
        {
            drawClaims.Add(DrawClaimReason.FiftyMoveRule);
        }
        ChessGame position = ChessGame.FromFen(record.InitialFen);
        string[] moves = new string[record.Moves.Count];
        GameMoveNotation[] notation = new GameMoveNotation[moves.Length];
        for (int index = 0; index < moves.Length; index++)
        {
            CoordinateMove move = record.Moves[index];
            string coordinate = move.ToString();
            moves[index] = coordinate;
            GameMoveKind kind = ClassifyMove(position, move, coordinate);
            notation[index] = PlayRecordedMove(position, move) with { Kind = kind };
        }
        return new(moves, legalMoves, drawClaims, notation);
    }

    public GamePosition? Play(string rulesRecord, string move)
    {
        if (!CoordinateMove.TryParse(move, out CoordinateMove coordinate))
        {
            return null;
        }

        ChessGame game = ChessGame.FromRecordJson(rulesRecord);
        return game.MakeMove(coordinate) == MoveResult.None ? null : ReadPosition(game);
    }

    public GameReplayLine ReadReplay(string rulesRecord)
    {
        GameRecord record = GameRecord.Deserialize(rulesRecord);
        ChessGame game = ChessGame.FromFen(record.InitialFen);
        GameReplayFrame[] frames = new GameReplayFrame[record.Moves.Count];
        for (int index = 0; index < frames.Length; index++)
        {
            CoordinateMove move = record.Moves[index];
            GameMoveNotation notation = PlayRecordedMove(game, move);
            frames[index] = new(move.ToString(), notation.San, game.ToFen(), notation.MoveNumber, notation.Color);
        }
        return new(record.InitialFen, frames);
    }

    private static GameMoveNotation PlayRecordedMove(ChessGame game, CoordinateMove move)
    {
        GameMoveNotation notation = new(game.FormatSan(move), game.FullmoveNumber.ToString(CultureInfo.InvariantCulture),
            ToColor(game.CurrentColor));
        game.MakeMove(move);
        return notation;
    }

    private static GameMoveKind ClassifyMove(ChessGame game, CoordinateMove move, string coordinate)
    {
        PieceValue piece = game.GetPiece(move.Source).Value;
        int fileChange = Math.Abs(coordinate[0] - coordinate[2]);
        if (piece == PieceValue.King && fileChange == 2)
        {
            return GameMoveKind.Castling;
        }
        if (piece == PieceValue.Pawn && fileChange == 1 && game.GetPiece(move.Target).IsEmpty)
        {
            return GameMoveKind.EnPassant;
        }
        return GameMoveKind.Standard;
    }

    public bool HasInsufficientMatingMaterial(string fen, PlayerColor attacker)
    {
        PieceColor attackingColor = attacker == PlayerColor.White ? PieceColor.White : PieceColor.Black;
        Span<ChessPiece> board = stackalloc ChessPiece[64];
        ChessGame.FromFen(fen).CopyBoardTo(board);

        int attackingMinors = 0;
        bool attackerHasKnight = false;
        int bishopSquareColors = 0;
        bool defenderHasNonQueen = false;
        bool defenderHasPawnOrKnight = false;
        for (int index = 0; index < board.Length; index++)
        {
            ChessPiece piece = board[index];
            if (piece.IsEmpty || piece.Value == PieceValue.King)
            {
                continue;
            }

            if (piece.Color == attackingColor)
            {
                if (piece.Value is PieceValue.Pawn or PieceValue.Rook or PieceValue.Queen)
                {
                    return false;
                }
                attackingMinors++;
                attackerHasKnight |= piece.Value == PieceValue.Knight;
            }
            else
            {
                defenderHasNonQueen |= piece.Value != PieceValue.Queen;
                defenderHasPawnOrKnight |= piece.Value is PieceValue.Pawn or PieceValue.Knight;
            }

            if (piece.Value == PieceValue.Bishop)
            {
                int squareColor = (index / 8 + index % 8) % 2;
                bishopSquareColors |= 1 << squareColor;
            }
        }

        if (attackingMinors == 0)
        {
            return true;
        }

        // Count the defender's pieces too. They can block their own king in a mating position.
        if (attackerHasKnight)
        {
            return attackingMinors == 1 && !defenderHasNonQueen;
        }

        const int bothSquareColors = 0b11;
        return bishopSquareColors != bothSquareColors && !defenderHasPawnOrKnight;
    }

    public GamePosition? ClaimDraw(string rulesRecord, DrawClaimReason reason, string? intendedMove)
    {
        CoordinateMove? move = null;
        if (intendedMove is not null)
        {
            if (!CoordinateMove.TryParse(intendedMove, out CoordinateMove coordinate))
            {
                return null;
            }
            move = coordinate;
        }

        DrawClaim claim = reason switch
        {
            DrawClaimReason.ThreefoldRepetition => DrawClaim.ThreefoldRepetition,
            DrawClaimReason.FiftyMoveRule => DrawClaim.FiftyMoveRule,
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
        ChessGame game = ChessGame.FromRecordJson(rulesRecord);
        return game.ClaimDraw(claim, move) ? ReadPosition(game) : null;
    }

    private static GamePosition ReadPosition(ChessGame game)
    {
        GameEndReason? endReason = game.Outcome.Reason switch
        {
            FinishReason.None => null,
            FinishReason.Checkmate => GameEndReason.Checkmate,
            FinishReason.Stalemate => GameEndReason.Stalemate,
            FinishReason.DeadPosition => GameEndReason.DeadPosition,
            FinishReason.FivefoldRepetition => GameEndReason.FivefoldRepetition,
            FinishReason.SeventyFiveMoveRule => GameEndReason.SeventyFiveMoveRule,
            FinishReason.ThreefoldRepetition => GameEndReason.ThreefoldRepetition,
            FinishReason.FiftyMoveRule => GameEndReason.FiftyMoveRule,
            _ => throw new InvalidOperationException("Unexpected chess finish reason.")
        };
        PlayerColor? winner = game.Outcome.Winner == PieceColor.None ? null : ToColor(game.Outcome.Winner);
        return new(GameRecord.Serialize(game.ExportRecord()), game.ToFen(), ToColor(game.CurrentColor), winner, endReason, game.PlyCount);
    }

    private static PlayerColor ToColor(PieceColor color) => color switch
    {
        PieceColor.White => PlayerColor.White,
        PieceColor.Black => PlayerColor.Black,
        _ => throw new InvalidOperationException("Unexpected chess player color.")
    };
}

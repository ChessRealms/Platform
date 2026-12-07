using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Application.Games;

public sealed record GameMoveList(IReadOnlyList<string> Moves, IReadOnlyList<string> LegalMoves,
    IReadOnlyList<DrawClaimReason> DrawClaims, IReadOnlyList<GameMoveNotation> MoveNotation);

public readonly record struct GameMoveNotation(string San, string MoveNumber, PlayerColor Color,
    GameMoveKind Kind = GameMoveKind.Standard);

public enum GameMoveKind
{
    Standard,
    Castling,
    EnPassant
}

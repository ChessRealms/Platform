namespace ChessRealms.Platform.Api.Controllers;

public sealed record GameBoardResponse(GameResponse Game, IReadOnlyList<string> Moves, IReadOnlyList<string> LegalMoves,
    IReadOnlyList<string> DrawClaims, GameBoardPlayerResponse WhitePlayer, GameBoardPlayerResponse BlackPlayer,
    IReadOnlyList<GameMoveNotationResponse> MoveNotation);

public sealed record GameMoveNotationResponse(string San, string MoveNumber, string Color);

public sealed record GameBoardPlayerResponse(string? DisplayName, bool IsGuest);

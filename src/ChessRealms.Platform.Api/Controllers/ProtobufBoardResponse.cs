using System.Globalization;

using ChessRealms.Platform.Api.Contracts.Games.V1;
using ChessRealms.Platform.Application.Games;
using ChessRealms.Platform.Domain.Games;

namespace ChessRealms.Platform.Api.Controllers;

internal static class ProtobufBoardResponse
{
    public const string MediaType = "application/protobuf";

    public static BoardResponse From(GameBoardSnapshot board, GameMoveList moves, long? afterRevision, long? afterPly,
        DateTimeOffset now)
    {
        int ply = moves.Moves.Count;
        BoardState state = ReadState(GameResponse.From(board, now), moves);
        BoardResponse response = new() { Revision = (ulong)board.Revision, Ply = (ulong)ply, State = state };
        if (afterRevision < board.Revision && afterPly is >= 0 && afterPly <= ply)
        {
            response.BasePly = (ulong)afterPly.Value;
            for (int index = (int)afterPly.Value; index < ply; index++)
            {
                GameMoveNotation notation = moves.MoveNotation[index];
                response.Frames.Add(new MoveFrame
                {
                    Move = moves.Moves[index],
                    San = notation.San,
                    Kind = notation.Kind switch
                    {
                        GameMoveKind.Standard => MoveKind.Standard,
                        GameMoveKind.Castling => MoveKind.Castling,
                        GameMoveKind.EnPassant => MoveKind.EnPassant,
                        _ => throw new InvalidOperationException("Unsupported board move kind.")
                    }
                });
            }
            return response;
        }

        BoardSnapshot snapshot = new()
        {
            GameId = board.Id.ToString("D"),
            Fen = board.Fen,
            WhitePlayer = ReadPlayer(board.WhitePlayer, board.WhiteDisplayName),
            BlackPlayer = ReadPlayer(board.BlackPlayer, board.BlackDisplayName)
        };
        for (int index = 0; index < ply; index++)
        {
            GameMoveNotation notation = moves.MoveNotation[index];
            snapshot.History.Add(new HistoryEntry
            {
                Move = moves.Moves[index],
                San = notation.San,
                MoveNumber = notation.MoveNumber,
                Color = notation.Color.ToString()
            });
        }
        response.Snapshot = snapshot;
        return response;
    }

    private static BoardState ReadState(GameResponse game, GameMoveList moves)
    {
        BoardState state = new() { Status = game.Status, ServerTime = FormatTimestamp(game.ServerTime) };
        state.LegalMoves.AddRange(moves.LegalMoves);
        state.DrawClaims.AddRange(moves.DrawClaims.Select(reason => reason.ToString()));
        if (game.SideToMove is { } sideToMove)
        {
            state.SideToMove = sideToMove;
        }
        if (game.Winner is { } winner)
        {
            state.Winner = winner;
        }
        if (game.EndReason is { } endReason)
        {
            state.EndReason = endReason;
        }
        if (game.DrawOfferedBy is { } drawOfferedBy)
        {
            state.DrawOfferedBy = drawOfferedBy;
        }
        if (game.InvitationExpiresAt is { } invitationExpiresAt)
        {
            state.InvitationExpiresAt = FormatTimestamp(invitationExpiresAt);
        }
        if (game.RematchExpiresAt is { } rematchExpiresAt)
        {
            state.RematchExpiresAt = FormatTimestamp(rematchExpiresAt);
        }
        if (game.RematchOfferedBy is { } rematchOfferedBy)
        {
            state.RematchOfferedBy = rematchOfferedBy;
        }
        if (game.RematchGameId is { } rematchGameId)
        {
            state.RematchGameId = rematchGameId.ToString("D");
        }
        if (game.Clock is { } clock)
        {
            state.Clock = new BoardClock
            {
                TimeControl = clock.TimeControl,
                WhiteMilliseconds = clock.WhiteMilliseconds,
                BlackMilliseconds = clock.BlackMilliseconds
            };
            if (clock.TurnDeadline is { } turnDeadline)
            {
                state.Clock.TurnDeadline = FormatTimestamp(turnDeadline);
            }
        }
        return state;
    }

    private static BoardPlayer ReadPlayer(GameParticipant participant, string? displayName)
    {
        BoardPlayer player = new() { Id = participant.Id.ToString("D"), IsGuest = participant.IsGuest };
        if (displayName is not null)
        {
            player.DisplayName = displayName;
        }
        return player;
    }

    private static string FormatTimestamp(DateTimeOffset time) =>
        time.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
}

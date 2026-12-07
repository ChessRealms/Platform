import { create, toBinary } from '@bufbuild/protobuf';
import { GameBoard } from './game.models';
import { BoardResponse, BoardResponseSchema, MoveFrame } from './protobuf/live_game_board_v1_pb';

export function boardSnapshotMessage(board: GameBoard): BoardResponse {
  return create(BoardResponseSchema, {
    revision: BigInt(board.game.revision),
    ply: BigInt(board.moves.length),
    state: boardState(board),
    snapshot: {
      gameId: board.game.id,
      fen: board.game.fen,
      whitePlayer: { ...board.whitePlayer, id: board.game.whitePlayerId,
        displayName: board.whitePlayer.displayName ?? undefined },
      blackPlayer: { ...board.blackPlayer, id: board.game.blackPlayerId,
        displayName: board.blackPlayer.displayName ?? undefined },
      history: board.moveNotation.map((notation, index) => ({ ...notation, move: board.moves[index] })),
    },
  });
}

export function boardUpdateMessage(
  board: GameBoard, basePly: number, frames: Omit<MoveFrame, '$typeName' | '$unknown'>[],
): BoardResponse {
  return create(BoardResponseSchema, {
    revision: BigInt(board.game.revision),
    basePly: BigInt(basePly),
    ply: BigInt(basePly + frames.length),
    state: boardState(board),
    frames,
  });
}

export function boardBytes(response: BoardResponse): ArrayBuffer {
  return new Uint8Array(toBinary(BoardResponseSchema, response)).buffer;
}

function boardState({ game, legalMoves, drawClaims }: GameBoard) {
  return {
    status: game.status,
    sideToMove: game.status === 'Active' ? game.sideToMove ?? undefined : undefined,
    winner: game.winner ?? undefined,
    endReason: game.endReason ?? undefined,
    drawOfferedBy: game.drawOfferedBy ?? undefined,
    invitationExpiresAt: game.invitationExpiresAt ?? undefined,
    rematchExpiresAt: game.rematchExpiresAt ?? undefined,
    rematchOfferedBy: game.rematchOfferedBy ?? undefined,
    rematchGameId: game.rematchGameId ?? undefined,
    clock: game.clock ? { ...game.clock, turnDeadline: game.clock.turnDeadline ?? undefined } : undefined,
    serverTime: game.serverTime,
    legalMoves,
    drawClaims,
  };
}

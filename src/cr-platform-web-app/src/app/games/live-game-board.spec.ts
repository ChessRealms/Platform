import { squareIndex } from './chess-board/board-position';
import { parseFenPlacement } from './chess-board/fen-placement';
import { boardSnapshotMessage, boardUpdateMessage } from './game-board-test-fixtures';
import { GameBoard, PlayerColor } from './game.models';
import { applyBoardResponse } from './live-game-board';
import { MoveKind } from './protobuf/live_game_board_v1_pb';

const id = '1ae1fd73-7d50-43e2-bc5c-f9ef232fcdad';

function board(fen: string, sideToMove: PlayerColor, revision = 1): GameBoard {
  return {
    game: {
      id, fen, sideToMove, revision, status: 'Active',
      whitePlayerId: 'white', blackPlayerId: 'black', whiteGuestName: null, blackGuestName: null,
      winner: null, endReason: null, drawOfferedBy: null, invitationExpiresAt: null,
      rematchExpiresAt: null, rematchOfferedBy: null, rematchGameId: null, clock: null,
      serverTime: '2026-01-01T00:00:00Z',
    },
    moves: [], moveNotation: [], legalMoves: [], drawClaims: [],
    whitePlayer: { displayName: 'White', isGuest: false },
    blackPlayer: { displayName: 'Black', isGuest: false },
  };
}

describe('applyBoardResponse', () => {
  it.each([
    ['r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1', 'e1g1', 'O-O', MoveKind.CASTLING,
      'r3k2r/8/8/8/8/8/8/R4RK1', 'White', '1'],
    ['7k/8/8/3pP3/8/8/8/7K w - d6 0 2', 'e5d6', 'exd6', MoveKind.EN_PASSANT,
      '7k/8/3P4/8/8/8/8/7K', 'White', '2'],
    ['7k/8/8/8/8/8/p7/7K b - - 0 37', 'a2a1q', 'a1=Q+', MoveKind.STANDARD,
      '7k/8/8/8/8/8/8/q6K', 'Black', '37'],
  ] satisfies [string, string, string, MoveKind, string, PlayerColor, string][])(
    'projects %s with move %s to the engine position',
    (fen, move, san, kind, expected, color, moveNumber) => {
      const current = applyBoardResponse(null, id, boardSnapshotMessage(board(fen, color)))!;
      const recipientTurn = color === 'White' ? 'Black' : 'White';
      const response = boardUpdateMessage(board(fen, recipientTurn, 2), 0, [{ move, san, kind }]);
      const updated = applyBoardResponse(current, id, response)!;
      expect(updated.cells).toEqual(parseFenPlacement(expected));
      expect(updated.moves).toEqual([move]);
      expect(updated.moveNotation).toEqual([{ san, moveNumber, color }]);
      expect(applyBoardResponse(updated, id, response)).toBe(updated);
      expect(current.cells).toEqual(parseFenPlacement(fen));
    },
  );

  it('rejects a partial batch and keeps the applied board and history intact', () => {
    const initial = board('rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1', 'White');
    const current = applyBoardResponse(null, id, boardSnapshotMessage(initial))!;
    const response = boardUpdateMessage(board(initial.game.fen, 'White', 3), 0, [
      { move: 'e2e4', san: 'e4', kind: MoveKind.STANDARD },
      { move: 'e5e4', san: 'exe4', kind: MoveKind.STANDARD },
    ]);
    expect(applyBoardResponse(current, id, response)).toBeNull();
    expect(current.cells[squareIndex('e2')!]).toBe('P');
    expect(current.cells[squareIndex('e4')!]).toBeNull();
    expect(current.moves).toEqual([]);
  });

  it('keeps the cells and history for a state-only response', () => {
    const initial = board('7k/8/8/8/8/8/P7/7K w - - 0 1', 'White');
    const current = applyBoardResponse(null, id, boardSnapshotMessage(initial))!;
    const offered = { ...initial, game: { ...initial.game, revision: 2, drawOfferedBy: 'White' as const } };
    const updated = applyBoardResponse(current, id, boardUpdateMessage(offered, 0, []))!;
    expect(updated.game.drawOfferedBy).toBe('White');
    expect(updated.cells).toBe(current.cells);
    expect(updated.moves).toBe(current.moves);
    expect(updated.moveNotation).toBe(current.moveNotation);
  });
});

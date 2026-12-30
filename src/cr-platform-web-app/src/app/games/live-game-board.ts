import { BoardPosition } from './chess-board/board-position';
import { BoardCell } from './chess-board/fen-placement';
import { GameBoard, GameMoveNotation, GameState, GameStatus, PlayerColor } from './game.models';
import { BoardResponse, BoardState, MoveFrame, MoveKind } from './protobuf/live_game_board_v1_pb';

const gameStatuses: ReadonlySet<string> = new Set<GameStatus>([
  'Pending', 'Active', 'Finished', 'Declined', 'Cancelled', 'Expired',
]);
const coordinateMove = /^[a-h][1-8][a-h][1-8][qrbn]?$/;
const maximumCursor = BigInt(Number.MAX_SAFE_INTEGER);

type GameSeats = Pick<GameState,
  'id' | 'whitePlayerId' | 'blackPlayerId' | 'whiteGuestName' | 'blackGuestName'>;

interface MoveNumbering {
  color: PlayerColor;
  number: bigint;
}

export interface LiveGameBoard extends Omit<GameBoard, 'game'> {
  game: GameState;
  position: BoardPosition;
  nextMove: MoveNumbering;
}

export function applyBoardResponse(
  current: LiveGameBoard | null, gameId: string, response: BoardResponse,
): LiveGameBoard | null {
  const { revision, basePly, ply, frames, state, snapshot } = response;
  if (!state || revision > maximumCursor || basePly > ply || ply > maximumCursor) {
    return null;
  }

  if (snapshot) {
    const { whitePlayer, blackPlayer, history } = snapshot;
    if (snapshot.gameId !== gameId || basePly !== 0n || frames.length !== 0 ||
        !whitePlayer?.id || !blackPlayer?.id || BigInt(history.length) !== ply) {
      return null;
    }
    const [, side, , , , fullmove] = snapshot.fen.trim().split(/\s+/);
    if ((side !== 'w' && side !== 'b') || !/^[1-9][0-9]*$/.test(fullmove ?? '') ||
        history.some(entry => !coordinateMove.test(entry.move) || !entry.san ||
          !/^[1-9][0-9]*$/.test(entry.moveNumber) || !isColor(entry.color))) {
      return null;
    }
    const nextMove: MoveNumbering = { color: side === 'w' ? 'White' : 'Black', number: BigInt(fullmove) };
    const game = readGameState({
      id: gameId,
      whitePlayerId: whitePlayer.id,
      blackPlayerId: blackPlayer.id,
      whiteGuestName: whitePlayer.isGuest ? whitePlayer.displayName ?? null : null,
      blackGuestName: blackPlayer.isGuest ? blackPlayer.displayName ?? null : null,
    }, Number(revision), state, nextMove.color);
    const position = current?.game.id === gameId ? current.position : new BoardPosition();
    if (!game || !position.importFen(snapshot.fen)) {
      return null;
    }
    return {
      game, position, nextMove,
      moves: history.map(entry => entry.move),
      moveNotation: history.map(({ san, moveNumber, color }) => ({ san, moveNumber, color: color as PlayerColor })),
      legalMoves: state.legalMoves,
      drawClaims: readDrawClaims(state),
      whitePlayer: { displayName: whitePlayer.displayName ?? null, isGuest: whitePlayer.isGuest },
      blackPlayer: { displayName: blackPlayer.displayName ?? null, isGuest: blackPlayer.isGuest },
    };
  }

  if (!current || current.game.id !== gameId) {
    return null;
  }
  if (revision <= BigInt(current.game.revision)) {
    return current;
  }
  if (basePly !== BigInt(current.moves.length) || BigInt(frames.length) !== ply - basePly) {
    return null;
  }

  const notation: GameMoveNotation[] = [];
  let { color, number } = current.nextMove;
  for (const frame of frames) {
    notation.push({ san: frame.san, moveNumber: number.toString(), color });
    if (color === 'Black') {
      number++;
    }
    color = color === 'White' ? 'Black' : 'White';
  }

  const game = readGameState(current.game, Number(revision), state, color);
  if (!game) {
    return null;
  }
  const position = current.position;
  if (frames.length && !position.applyBatch(() =>
    frames.every((frame, index) => applyFrame(position, frame, notation[index].color)))) {
    return null;
  }
  return {
    ...current,
    game,
    nextMove: { color, number },
    moves: frames.length ? [...current.moves, ...frames.map(frame => frame.move)] : current.moves,
    moveNotation: frames.length ? [...current.moveNotation, ...notation] : current.moveNotation,
    legalMoves: state.legalMoves,
    drawClaims: readDrawClaims(state),
  };
}

function applyFrame(position: BoardPosition, frame: MoveFrame, color: PlayerColor): boolean {
  if (!coordinateMove.test(frame.move) || !frame.san) {
    return false;
  }
  const from = frame.move.slice(0, 2);
  const to = frame.move.slice(2, 4);
  const piece = position.getPiece(from);
  if (!piece || (piece === piece.toUpperCase()) !== (color === 'White')) {
    return false;
  }
  const promotion = frame.move[4] as 'q' | 'r' | 'b' | 'n' | undefined;
  const promotes = color === 'White' ? piece === 'P' && to[1] === '8' : piece === 'p' && to[1] === '1';
  switch (frame.kind) {
    case MoveKind.STANDARD:
      if (promotes !== (promotion !== undefined)) {
        return false;
      }
      if (promotion) {
        const promoted = color === 'White' ? promotion.toUpperCase() as BoardCell : promotion;
        return position.makeMove(from, to) && position.setPiece(to, promoted);
      }
      return position.makeMove(from, to);
    case MoveKind.CASTLING:
      return !promotion && position.makeCastling(from, to);
    case MoveKind.EN_PASSANT:
      return !promotion && position.makeEnPassant(from, to);
    default:
      return false;
  }
}

function readGameState(seats: GameSeats, revision: number, state: BoardState, nextColor: PlayerColor): GameState | null {
  if (!gameStatuses.has(state.status) || !Number.isFinite(Date.parse(state.serverTime)) ||
      (state.status === 'Active' ? state.sideToMove !== nextColor : state.sideToMove !== undefined) ||
      (state.clock && state.clock.timeControl !== 'Blitz5')) {
    return null;
  }
  return {
    id: seats.id,
    whitePlayerId: seats.whitePlayerId,
    blackPlayerId: seats.blackPlayerId,
    whiteGuestName: seats.whiteGuestName,
    blackGuestName: seats.blackGuestName,
    revision,
    status: state.status as GameStatus,
    sideToMove: state.status === 'Active' ? nextColor : null,
    winner: isColor(state.winner) ? state.winner : null,
    endReason: state.endReason ?? null,
    drawOfferedBy: isColor(state.drawOfferedBy) ? state.drawOfferedBy : null,
    invitationExpiresAt: state.invitationExpiresAt ?? null,
    rematchExpiresAt: state.rematchExpiresAt ?? null,
    rematchOfferedBy: isColor(state.rematchOfferedBy) ? state.rematchOfferedBy : null,
    rematchGameId: state.rematchGameId ?? null,
    clock: state.clock ? {
      timeControl: 'Blitz5',
      whiteMilliseconds: state.clock.whiteMilliseconds,
      blackMilliseconds: state.clock.blackMilliseconds,
      turnDeadline: state.clock.turnDeadline ?? null,
      serverTime: state.serverTime,
    } : null,
    serverTime: state.serverTime,
  };
}

function isColor(color: string | undefined): color is PlayerColor {
  return color === 'White' || color === 'Black';
}

function readDrawClaims(state: BoardState): GameBoard['drawClaims'] {
  return state.drawClaims.filter(reason => reason === 'ThreefoldRepetition' || reason === 'FiftyMoveRule');
}

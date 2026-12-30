export type PlayerColor = 'White' | 'Black';
export type GameTimeControl = 'Blitz5';

export interface LiveMove {
  move: string;
  castling: boolean;
}

export interface GameClock {
  timeControl: GameTimeControl;
  whiteMilliseconds: number;
  blackMilliseconds: number;
  turnDeadline: string | null;
  serverTime: string;
}

export function turnRemaining(clock: GameClock): number {
  return clock.turnDeadline ? Date.parse(clock.turnDeadline) - Date.parse(clock.serverTime) : 0;
}
export type GameListFilter = 'Pending' | 'Active' | 'Finished' | 'ClosedInvitations';
export type GameStatus = Exclude<GameListFilter, 'ClosedInvitations'> | 'Declined' | 'Cancelled' | 'Expired';
export type GameInvitationAction = 'accept' | 'decline' | 'cancel';
export type GameRematchAction = 'offer' | 'accept';
export type DrawClaimReason = 'ThreefoldRepetition' | 'FiftyMoveRule';
export type GameFinishingAction =
  | { kind: 'resign' | 'offer' | 'accept' | 'decline' }
  | { kind: 'claim'; reason: DrawClaimReason; intendedMove?: string };

export interface GameState {
  id: string;
  whitePlayerId: string;
  blackPlayerId: string;
  whiteGuestName: string | null;
  blackGuestName: string | null;
  status: GameStatus;
  revision: number;
  sideToMove: PlayerColor | null;
  winner: PlayerColor | null;
  endReason: string | null;
  drawOfferedBy: PlayerColor | null;
  invitationExpiresAt: string | null;
  rematchExpiresAt: string | null;
  rematchOfferedBy: PlayerColor | null;
  rematchGameId: string | null;
  clock: GameClock | null;
  serverTime: string;
}

export interface Game extends GameState {
  fen: string;
}

export interface GameListItem {
  id: string;
  opponentId: string | null;
  opponentName: string | null;
  opponentIsGuest: boolean;
  color: PlayerColor;
  status: GameStatus;
  createdAt: string | null;
  invitationExpiresAt: string | null;
  isYourTurn: boolean;
  winner: PlayerColor | null;
  endReason: string | null;
  isLobby: boolean;
  timeControl: GameTimeControl | null;
}

export interface GameListPage {
  items: GameListItem[];
  nextCursor: string | null;
  serverTime: string;
}

export interface GameBoard {
  game: Game;
  moves: string[];
  moveNotation: GameMoveNotation[];
  legalMoves: string[];
  drawClaims: DrawClaimReason[];
  whitePlayer: GameBoardPlayer;
  blackPlayer: GameBoardPlayer;
}

export interface GameMoveNotation {
  san: string;
  moveNumber: string;
  color: PlayerColor;
}

export function formatMoveNotation(move: GameMoveNotation): string {
  return `${move.moveNumber}${move.color === 'White' ? '.' : '…'} ${move.san}`;
}

export interface GameBoardPlayer {
  displayName: string | null;
  isGuest: boolean;
}

export interface PrivateLobby {
  id: string;
  status: 'Open' | 'Joined' | 'Cancelled' | 'Expired';
  revision: number;
  expiresAt: string;
  serverTime: string;
  isOwner: boolean;
  hostName: string | null;
  guestName: string | null;
  gameId: string | null;
  timeControl: GameTimeControl | null;
}

export const gameIdPattern = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;

export function gameStartConflict(code: string | undefined): string | null {
  switch (code) {
    case 'PlayerReserved': return 'A player is confirming a Quick Play match. Try again when the offer ends.';
    case 'PlayerSearching': return 'A player is searching in Quick Play. That search must end before this game can start.';
    case 'PlayerAlreadyPlaying': return 'A player is already in an active game.';
    default: return null;
  }
}

export function invitationOutcome(status: GameStatus | undefined): string | undefined {
  switch (status) {
    case 'Declined': return 'Invitation declined';
    case 'Cancelled': return 'Invitation cancelled';
    case 'Expired': return 'Invitation expired';
    default: return undefined;
  }
}

export const finishReasons: Record<string, string> = {
  Checkmate: 'Checkmate', Stalemate: 'Stalemate', DeadPosition: 'Dead position',
  FivefoldRepetition: 'Fivefold repetition', SeventyFiveMoveRule: '75-move rule',
  Resignation: 'Resignation', DrawAgreement: 'By agreement',
  ResignationNoPossibleMate: 'Insufficient mating material after resignation',
  Timeout: 'Time expired', TimeoutNoPossibleMate: 'Time expired · Insufficient mating material',
  ThreefoldRepetition: 'Threefold repetition', FiftyMoveRule: '50-move rule',
};

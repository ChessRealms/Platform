import { GameMoveNotation, GameTimeControl, PlayerColor } from './game.models';

export interface ReplayClock {
  whiteMilliseconds: number;
  blackMilliseconds: number;
}

export interface ReplayMove extends GameMoveNotation {
  move: string;
  fen: string;
  atMs: number | null;
  clock: ReplayClock | null;
}

export interface GameReplay {
  initialFen: string;
  viewerColor: PlayerColor;
  timeControl: GameTimeControl | null;
  timingMode: 'recorded' | 'unavailable';
  initialClock: ReplayClock | null;
  moves: ReplayMove[];
  finish: { winner: PlayerColor | null; endReason: string | null; atMs: number | null; clock: ReplayClock | null };
}

import { linkedSignal } from '@angular/core';
import { BoardCell, parseFenPlacement } from './fen-placement';

const files = 'abcdefgh';
const emptyCells: readonly BoardCell[] = Object.freeze(Array<BoardCell>(64).fill(null));
const blackKingStart = 4;
const whiteKingStart = 60;

type SquareAddress = number | string;
type SquareChange = readonly [index: number, piece: BoardCell];

/** Indices run from a8 (0) to h8 (7), then a7 (8), through h1 (63), for either orientation. */
export const squareNames: readonly string[] = Object.freeze(
  emptyCells.map((_, index) => files[index % 8] + (8 - Math.floor(index / 8))),
);

export function squareIndex(square: SquareAddress): number | null {
  if (typeof square === 'number') {
    return Number.isInteger(square) && square >= 0 && square < 64 ? square : null;
  }
  if (!/^[a-h][1-8]$/.test(square)) {
    return null;
  }
  return (8 - Number(square[1])) * 8 + files.indexOf(square[0]);
}

/** The confirmed king move determines the rook's path for both placement and animation. */
export function castlingRookMove(from: number, to: number): [from: number, to: number] | null {
  if (from !== blackKingStart && from !== whiteKingStart) {
    return null;
  }
  if (to === from + 2) {
    return [from + 3, from + 1];
  }
  return to === from - 2 ? [from - 4, from - 1] : null;
}

/** Position of the pieces for display. Move methods apply moves already confirmed by the caller. */
export class BoardPosition {
  private readonly state;
  private draft?: BoardCell[];
  readonly cells;

  constructor(fen: () => string | undefined = () => undefined) {
    this.state = linkedSignal<string | undefined, readonly BoardCell[]>({
      source: fen,
      computation: (value, previous) =>
        (value === undefined ? null : parseFenPlacement(value)) ?? previous?.value ?? emptyCells,
    });
    this.cells = this.state.asReadonly();
  }

  importFen(fen: string): boolean {
    if (this.draft) {
      return false;
    }
    const imported = parseFenPlacement(fen);
    if (!imported) {
      return false;
    }

    this.state.set(imported);
    return true;
  }

  /** Moves in a batch see earlier edits, but readers of cells see only the committed position. */
  applyBatch(apply: () => boolean): boolean {
    if (this.draft) {
      return false;
    }
    const draft = this.cells().slice();
    this.draft = draft;
    try {
      if (!apply()) {
        return false;
      }
    } finally {
      this.draft = undefined;
    }
    this.state.set(Object.freeze(draft));
    return true;
  }

  private workingCells(): readonly BoardCell[] {
    return this.draft ?? this.cells();
  }

  getPiece(square: SquareAddress): BoardCell | undefined {
    const index = squareIndex(square);
    return index === null ? undefined : this.workingCells()[index];
  }

  setPiece(square: SquareAddress, piece: BoardCell): boolean {
    const index = squareIndex(square);
    if (index === null) {
      return false;
    }

    if (this.workingCells()[index] !== piece) {
      this.apply([[index, piece]]);
    }
    return true;
  }

  makeMove(from: SquareAddress, to: SquareAddress): boolean {
    const source = squareIndex(from);
    const destination = squareIndex(to);
    if (source === null || destination === null || source === destination) {
      return false;
    }

    const piece = this.workingCells()[source];
    if (!piece) {
      return false;
    }

    return this.apply([[source, null], [destination, piece]]);
  }

  makeCastling(from: SquareAddress, to: SquareAddress): boolean {
    const source = squareIndex(from);
    const destination = squareIndex(to);
    if (source === null || destination === null) {
      return false;
    }

    const rookMove = castlingRookMove(source, destination);
    if (!rookMove) {
      return false;
    }

    const [rookSource, rookDestination] = rookMove;
    const king = source === whiteKingStart ? 'K' : 'k';
    const rook = source === whiteKingStart ? 'R' : 'r';
    const cells = this.workingCells();
    if (
      cells[source] !== king || cells[rookSource] !== rook ||
      cells[destination] !== null || cells[rookDestination] !== null
    ) {
      return false;
    }

    return this.apply([[source, null], [rookSource, null], [destination, king], [rookDestination, rook]]);
  }

  makeEnPassant(from: SquareAddress, to: SquareAddress): boolean {
    const source = squareIndex(from);
    const destination = squareIndex(to);
    if (source === null || destination === null) {
      return false;
    }

    const sourceRow = Math.floor(source / 8);
    const destinationRow = Math.floor(destination / 8);
    const white = sourceRow === 3 && destinationRow === 2;
    const black = sourceRow === 4 && destinationRow === 5;
    const destinationFile = destination % 8;
    if ((!white && !black) || Math.abs(source % 8 - destinationFile) !== 1) {
      return false;
    }

    const capturedSquare = sourceRow * 8 + destinationFile;
    const pawn = white ? 'P' : 'p';
    const capturedPawn = white ? 'p' : 'P';
    const cells = this.workingCells();
    if (cells[source] !== pawn || cells[capturedSquare] !== capturedPawn || cells[destination] !== null) {
      return false;
    }

    return this.apply([[source, null], [capturedSquare, null], [destination, pawn]]);
  }

  private apply(changes: readonly SquareChange[]): true {
    const next = this.draft ?? this.cells().slice();
    for (const [index, piece] of changes) {
      next[index] = piece;
    }
    if (!this.draft) {
      this.state.set(Object.freeze(next));
    }
    return true;
  }
}

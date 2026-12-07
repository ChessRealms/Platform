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

/** Position of the pieces for display. Move methods apply moves already confirmed by the caller. */
export class BoardPosition {
  private readonly state;
  readonly cells;

  constructor(source: () => string | readonly BoardCell[] | undefined = () => undefined) {
    this.state = linkedSignal<string | readonly BoardCell[] | undefined, readonly BoardCell[]>({
      source,
      computation: (position, previous) => {
        const cells = typeof position === 'string' ? parseFenPlacement(position) : position;
        return cells?.length === 64 ? cells : previous?.value ?? emptyCells;
      },
    });
    this.cells = this.state.asReadonly();
  }

  importFen(fen: string): boolean {
    const imported = parseFenPlacement(fen);
    if (!imported) {
      return false;
    }

    this.state.set(imported);
    return true;
  }

  getPiece(square: SquareAddress): BoardCell | undefined {
    const index = squareIndex(square);
    return index === null ? undefined : this.cells()[index];
  }

  setPiece(square: SquareAddress, piece: BoardCell): boolean {
    const index = squareIndex(square);
    if (index === null) {
      return false;
    }

    const cells = this.cells();
    if (cells[index] !== piece) {
      this.apply(cells, [[index, piece]]);
    }
    return true;
  }

  makeMove(from: SquareAddress, to: SquareAddress): boolean {
    const source = squareIndex(from);
    const destination = squareIndex(to);
    if (source === null || destination === null || source === destination) {
      return false;
    }

    const cells = this.cells();
    const piece = cells[source];
    if (!piece) {
      return false;
    }

    return this.apply(cells, [[source, null], [destination, piece]]);
  }

  makeCastling(from: SquareAddress, to: SquareAddress): boolean {
    const source = squareIndex(from);
    const destination = squareIndex(to);
    if (destination === null || (source !== blackKingStart && source !== whiteKingStart)) {
      return false;
    }

    const kingSide = destination === source + 2;
    if (!kingSide && destination !== source - 2) {
      return false;
    }

    const rookSource = source + (kingSide ? 3 : -4);
    const rookDestination = source + (kingSide ? 1 : -1);
    const king = source === whiteKingStart ? 'K' : 'k';
    const rook = source === whiteKingStart ? 'R' : 'r';
    const cells = this.cells();
    if (
      cells[source] !== king || cells[rookSource] !== rook ||
      cells[destination] !== null || cells[rookDestination] !== null
    ) {
      return false;
    }

    return this.apply(cells, [[source, null], [rookSource, null], [destination, king], [rookDestination, rook]]);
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
    const cells = this.cells();
    if (cells[source] !== pawn || cells[capturedSquare] !== capturedPawn || cells[destination] !== null) {
      return false;
    }

    return this.apply(cells, [[source, null], [capturedSquare, null], [destination, pawn]]);
  }

  private apply(cells: readonly BoardCell[], changes: readonly SquareChange[]): true {
    const next = cells.slice();
    for (const [index, piece] of changes) {
      next[index] = piece;
    }
    this.state.set(Object.freeze(next));
    return true;
  }
}

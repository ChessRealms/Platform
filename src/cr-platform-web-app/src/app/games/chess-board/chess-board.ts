import { Component, computed, ElementRef, inject, input, output, signal } from '@angular/core';
import { PlayerColor } from '../game.models';
import { BoardPosition, squareNames } from './board-position';
import { BoardCell, PieceCode } from './fen-placement';

const pieces: Record<PieceCode, [string, string]> = {
  K: ['♔', 'White king'], Q: ['♕', 'White queen'], R: ['♖', 'White rook'],
  B: ['♗', 'White bishop'], N: ['♘', 'White knight'], P: ['♙', 'White pawn'],
  k: ['♚', 'Black king'], q: ['♛', 'Black queen'], r: ['♜', 'Black rook'],
  b: ['♝', 'Black bishop'], n: ['♞', 'Black knight'], p: ['♟', 'Black pawn'],
};

@Component({
  selector: 'cr-chess-board',
  templateUrl: './chess-board.html',
  styleUrl: './chess-board.css',
})
export class ChessBoard {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly fen = input<string>();
  readonly cells = input<readonly BoardCell[]>();
  readonly color = input.required<PlayerColor>();
  readonly selected = input<string | null>(null);
  readonly targets = input.required<ReadonlySet<string>>();
  readonly lastMove = input<string[]>([]);
  readonly squareSelected = output<string>();
  readonly focused = signal('');
  readonly position = new BoardPosition(() => this.cells() ?? this.fen());

  readonly squares = computed(() => {
    const squares = this.position.cells().map((piece, index) => ({
      name: squareNames[index],
      dark: (Math.floor(index / 8) + index % 8) % 2 === 1,
      glyph: piece ? pieces[piece][0] : '',
      description: piece ? pieces[piece][1] : 'empty',
    }));
    return this.color() === 'Black' ? squares.reverse() : squares;
  });
  readonly tabStop = computed(() => this.focused() || this.squares()[0]?.name);

  navigate(event: KeyboardEvent): void {
    const index = this.squares().findIndex(square => square.name === this.tabStop());
    let next: number;
    switch (event.key) {
      case 'ArrowLeft': next = index % 8 === 0 ? index : index - 1; break;
      case 'ArrowRight': next = index % 8 === 7 ? index : index + 1; break;
      case 'ArrowUp': next = Math.max(index % 8, index - 8); break;
      case 'ArrowDown': next = Math.min(56 + index % 8, index + 8); break;
      default: return;
    }
    event.preventDefault();
    this.host.nativeElement.querySelector<HTMLElement>(`[data-square="${this.squares()[next]?.name}"]`)?.focus();
  }
}

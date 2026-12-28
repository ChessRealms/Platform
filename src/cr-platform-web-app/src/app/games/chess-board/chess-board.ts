import { Component, computed, effect, ElementRef, inject, input, output, signal, viewChild } from '@angular/core';
import { Observable } from 'rxjs';
import { PlayerColor } from '../game.models';
import { BoardPosition, squareNames } from './board-position';
import { BoardCell, PieceCode } from './fen-placement';

const pieces: Record<PieceCode, { asset: string; description: string }> = {
  K: { asset: 'wk.svg', description: 'White king' },
  Q: { asset: 'wq.svg', description: 'White queen' },
  R: { asset: 'wr.svg', description: 'White rook' },
  B: { asset: 'wb.svg', description: 'White bishop' },
  N: { asset: 'wn.svg', description: 'White knight' },
  P: { asset: 'wp.svg', description: 'White pawn' },
  k: { asset: 'bk.svg', description: 'Black king' },
  q: { asset: 'bq.svg', description: 'Black queen' },
  r: { asset: 'br.svg', description: 'Black rook' },
  b: { asset: 'bb.svg', description: 'Black bishop' },
  n: { asset: 'bn.svg', description: 'Black knight' },
  p: { asset: 'bp.svg', description: 'Black pawn' },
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
  readonly liveMoves = input<Observable<string>>();
  readonly squareSelected = output<string>();
  readonly focused = signal('');
  readonly position = new BoardPosition(() => this.cells() ?? this.fen());
  private readonly moveSound = viewChild<ElementRef<HTMLAudioElement>>('moveSound');
  protected readonly soundEnabled = signal(true);

  constructor() {
    effect(onCleanup => {
      const audio = this.moveSound()?.nativeElement;
      const moves = this.liveMoves();
      if (audio && moves) {
        const subscription = moves.subscribe(() => this.playMoveSound(audio));
        onCleanup(() => {
          subscription.unsubscribe();
          if (!audio.paused) {
            audio.pause();
          }
        });
      }
    });
  }

  protected toggleSound(audio: HTMLAudioElement): void {
    this.soundEnabled.update(enabled => !enabled);
    if (!this.soundEnabled()) {
      audio.pause();
    }
  }

  private async playMoveSound(audio: HTMLAudioElement): Promise<void> {
    if (!this.soundEnabled()) {
      return;
    }
    try {
      audio.currentTime = 0;
      await audio.play();
    } catch {
      // Playback may be blocked until the player interacts with the page.
    }
  }

  readonly squares = computed(() => {
    const squares = this.position.cells().map((piece, index) => ({
      name: squareNames[index],
      dark: (Math.floor(index / 8) + index % 8) % 2 === 1,
      piece: piece ? pieces[piece] : null,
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

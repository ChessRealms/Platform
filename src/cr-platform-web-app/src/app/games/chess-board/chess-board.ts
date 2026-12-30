import { DOCUMENT } from '@angular/common';
import {
  Component, computed, effect, ElementRef, inject, input, linkedSignal, output, signal, viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { fromEvent, Observable } from 'rxjs';
import { LiveMove, PlayerColor } from '../game.models';
import { BoardPosition, castlingRookMove, squareIndex, squareNames } from './board-position';
import { PieceCode } from './fen-placement';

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

interface MovingPiece {
  destination: number;
  asset: string;
  left: number;
  top: number;
  offset: string;
}

@Component({
  selector: 'cr-chess-board',
  templateUrl: './chess-board.html',
  styleUrl: './chess-board.css',
})
export class ChessBoard {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly position = input.required<BoardPosition>();
  readonly color = input.required<PlayerColor>();
  readonly selected = input<string | null>(null);
  readonly targets = input.required<ReadonlySet<string>>();
  readonly lastMove = input<string[]>([]);
  readonly liveMoves = input<Observable<LiveMove>>();
  readonly squareSelected = output<string>();
  readonly focused = signal('');
  private readonly moveSound = viewChild<ElementRef<HTMLAudioElement>>('moveSound');
  protected readonly soundEnabled = signal(true);
  protected readonly reducedMotion = signal(false);
  private readonly animationsEnabled = signal(true);
  protected readonly animateMoves = computed(() => this.animationsEnabled() && !this.reducedMotion());

  // A new position invalidates the overlay even when no live move follows (e.g. recovery).
  protected readonly movingPieces = linkedSignal({
    source: () => [this.position().cells(), this.color(), this.animateMoves(), this.liveMoves()],
    computation: (): MovingPiece[] => [],
  });

  constructor() {
    const preference = inject(DOCUMENT).defaultView?.matchMedia?.('(prefers-reduced-motion: reduce)');
    if (preference) {
      this.reducedMotion.set(preference.matches);
      fromEvent(preference, 'change').pipe(takeUntilDestroyed())
        .subscribe(() => this.reducedMotion.set(preference.matches));
    }

    effect(onCleanup => {
      const audio = this.moveSound()?.nativeElement;
      const moves = this.liveMoves();
      if (!moves) {
        return;
      }
      const subscription = moves.subscribe(move => {
        if (audio) {
          void this.playMoveSound(audio);
        }
        if (this.animateMoves()) {
          this.movingPieces.set(this.movement(move));
        }
      });
      onCleanup(() => {
        subscription.unsubscribe();
        if (audio && !audio.paused) {
          audio.pause();
        }
      });
    });
  }

  protected toggleAnimations(): void {
    this.animationsEnabled.update(enabled => !enabled);
  }

  protected finishMovement(piece: MovingPiece): void {
    // The first piece also finishes the rook in castling. Ignore events from replaced moves.
    if (this.movingPieces()[0] === piece) {
      this.movingPieces.set([]);
    }
  }

  private movement({ move, castling }: LiveMove): MovingPiece[] {
    const from = squareIndex(move.slice(0, 2))!;
    const to = squareIndex(move.slice(2, 4))!;
    const paths = [[from, to]];
    if (castling) {
      const rook = castlingRookMove(from, to);
      if (!rook) {
        return [];
      }
      paths.push(rook);
    }

    const orient = (index: number) => this.color() === 'White' ? index : 63 - index;
    const moving: MovingPiece[] = [];
    for (const [source, destination] of paths) {
      const piece = this.position().getPiece(destination);
      if (!piece) {
        return [];
      }
      // The confirmed position already contains the promoted piece.
      const sprite = move.length === 5 ? (move[3] === '8' ? 'P' : 'p') : piece;
      const start = orient(source);
      const end = orient(destination);
      const dx = start % 8 - end % 8;
      const dy = Math.floor(start / 8) - Math.floor(end / 8);
      moving.push({
        destination, asset: pieces[sprite].asset,
        left: (end % 8) * 12.5, top: Math.floor(end / 8) * 12.5,
        offset: `translate(${dx * 100}%, ${dy * 100}%)`,
      });
    }
    return moving;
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
    const moving = this.movingPieces();
    const squares = this.position().cells().map((piece, index) => ({
      name: squareNames[index],
      dark: (Math.floor(index / 8) + index % 8) % 2 === 1,
      piece: piece ? pieces[piece] : null,
      arriving: moving.some(sprite => sprite.destination === index),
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

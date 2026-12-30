import { DOCUMENT } from '@angular/common';
import { Component, computed, effect, inject, linkedSignal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ChessBoard } from './chess-board/chess-board';
import { GameBoardCommand, GameBoardSync } from './game-board-sync';
import { GameClocks } from './game-clocks';
import { GameFinishingActions } from './game-finishing-actions';
import {
  finishReasons, formatMoveNotation, GameState, GameFinishingAction, GameInvitationAction, GameRematchAction,
  invitationOutcome,
} from './game.models';
import { GamesApi } from './games-api';
import { guestGames } from './guest-games';
import { InvitationCountdown } from './invitation-countdown';

const promotionNames: Record<string, string> = { q: 'Queen', r: 'Rook', b: 'Bishop', n: 'Knight' };

@Component({
  selector: 'cr-game-page',
  providers: [GamesApi, GameBoardSync],
  imports: [ChessBoard, GameClocks, GameFinishingActions, InvitationCountdown, RouterLink],
  templateUrl: './game-page.html',
  styleUrl: './game-page.css',
})
export class GamePage {
  protected readonly sync = inject(GameBoardSync);
  private readonly document = inject(DOCUMENT);
  private readonly router = inject(Router);
  protected readonly guest = inject(guestGames);
  protected readonly gameRoot = this.guest ? '/guest/games' : '/games';

  readonly game = this.sync.game;
  private readonly moveOptions = computed(() => {
    const board = this.sync.board();
    return board?.game.status === 'Active' ? JSON.stringify([
      board.game.id, this.sync.playerId(), board.position.cells(), board.game.sideToMove, [...board.legalMoves].sort(),
    ]) : null;
  });
  readonly selected = linkedSignal({
    source: this.moveOptions,
    computation: (): string | null => null,
  });
  readonly promotion = linkedSignal({
    source: this.moveOptions,
    computation: (): string[] => [],
  });
  readonly promotionNames = promotionNames;
  protected readonly boardErrorMessages = {
    'sign-in-required': this.guest ? 'This guest session is unavailable.' : 'Sign in to see this game.',
    'not-found': 'This game is unavailable.',
    connection: 'Connection interrupted. The board will retry automatically.',
  };
  readonly color = computed(() => this.game()?.blackPlayerId === this.sync.playerId() ? 'Black' : 'White');
  readonly targets = computed(() => new Set((this.sync.board()?.legalMoves ?? [])
    .filter(move => move.slice(0, 2) === this.selected()).map(move => move.slice(2, 4))));
  readonly lastMove = computed(() => {
    const move = this.sync.board()?.moves.at(-1);
    return move ? [move.slice(0, 2), move.slice(2, 4)] : [];
  });
  protected readonly formatMove = formatMoveNotation;
  protected readonly closedInvitation = computed(() => invitationOutcome(this.game()?.status));
  readonly status = computed(() => {
    const game = this.game();
    if (!game) {
      return 'Loading game…';
    }
    if (game.status === 'Pending') {
      return this.color() === 'Black' ? 'Invitation to play Black' : 'Waiting for your opponent';
    }
    if (game.status === 'Finished') {
      const reason = game.endReason ? finishReasons[game.endReason] : undefined;
      return (game.winner ? `${game.winner} wins` : 'Draw') + (reason ? ` · ${reason}` : '');
    }
    return this.closedInvitation() ?? (game.sideToMove === this.color() ? 'Your turn' : `${game.sideToMove} to move`);
  });

  constructor() {
    effect(() => {
      const rematchId = this.sync.startedRematch();
      if (rematchId) {
        void this.router.navigate([this.gameRoot, rematchId]);
      } else if (this.sync.showReadyCheck()) {
        void this.router.navigate(['/games']);
      }
    });
  }

  gameLink(game: GameState): string {
    return new URL('/games/' + game.id, this.document.baseURI).href;
  }

  select(square: string): void {
    if (!this.sync.canAct() || this.promotion().length > 0) {
      return;
    }
    const moves = this.sync.board()?.legalMoves ?? [];
    const selected = this.selected();
    const choices = selected ? moves.filter(move => move.startsWith(selected + square)) : [];
    if (choices.length > 1) {
      this.promotion.set(choices);
    } else if (choices.length === 1) {
      this.play(choices[0]);
    } else {
      this.selected.set(square !== selected && moves.some(move => move.startsWith(square)) ? square : null);
    }
  }

  clearSelection(): void {
    this.selected.set(null);
    this.promotion.set([]);
  }

  play(move: string): void {
    this.submit({ kind: 'move', move });
  }

  protected updateInvitation(action: GameInvitationAction): void {
    this.submit({ kind: 'invitation', action });
  }

  protected updateRematch(action: GameRematchAction): void {
    this.submit({ kind: 'rematch', action });
  }

  finish(action: GameFinishingAction): void {
    this.submit(action);
  }

  private submit(command: GameBoardCommand): void {
    if (this.sync.submit(command) && command.kind !== 'offer' && command.kind !== 'decline') {
      this.clearSelection();
    }
  }
}

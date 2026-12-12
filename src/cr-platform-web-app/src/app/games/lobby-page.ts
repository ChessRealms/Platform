import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, exhaustMap, filter, finalize, merge, Subject, switchMap, tap, timer } from 'rxjs';
import { gameIdPattern, gameStartConflict, PrivateLobby } from './game.models';
import { GamesApi } from './games-api';
import { guestGames } from './guest-games';
import { InvitationCountdown } from './invitation-countdown';
import { deadlineFromServer, remainingUntil, ServerDeadline } from './server-deadline';

const unavailableMessage = 'This invitation is unavailable. Ask the host for a new link.';

@Component({
  selector: 'cr-lobby-page',
  imports: [FormsModule, InvitationCountdown, RouterLink],
  providers: [GamesApi],
  templateUrl: './lobby-page.html',
  styles: `
    .lobby-player {
      overflow-wrap: anywhere;
    }
  `,
})
export class LobbyPage {
  private readonly api = inject(GamesApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);
  private readonly router = inject(Router);
  protected readonly id = inject(ActivatedRoute).snapshot.paramMap.get('lobbyId') ?? '';
  protected readonly guest = inject(guestGames);
  private readonly refresh = new Subject<void>();
  protected readonly lobby = signal<PrivateLobby | null>(null);
  protected readonly deadline = signal<ServerDeadline | null>(null);
  protected readonly deadlineElapsed = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly joinConflict = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly copyStatus = signal<string | null>(null);
  protected displayName = '';

  constructor() {
    if (!gameIdPattern.test(this.id)) {
      this.showUnavailable('This invitation link is invalid.');
      return;
    }

    const expiry = toObservable(this.deadline).pipe(
      switchMap(deadline => deadline ? timer(Math.max(0, Math.ceil(remainingUntil(deadline)))).pipe(
        tap(() => this.deadlineElapsed.set(true)),
      ) : EMPTY),
    );
    const scheduledReads = merge(timer(0, 3000), expiry).pipe(filter(() => !this.busy()));
    merge(scheduledReads, this.refresh).pipe(
      filter(() => !this.unavailable() && (!this.lobby() || this.lobby()?.status === 'Open')),
      exhaustMap(() => this.api.lobby(this.id).pipe(catchError((error: HttpErrorResponse) => {
        if (error.status === 404) {
          this.showUnavailable(unavailableMessage);
        } else if (error.status === 401) {
          this.showUnavailable('Sign in to open this invitation.');
        } else {
          this.error.set('Could not load the invitation. Retrying…');
        }
        return EMPTY;
      }))),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(lobby => this.receive(lobby));
  }

  protected get link(): string {
    return new URL('/lobbies/' + this.id, this.document.baseURI).href;
  }

  protected async copy(input: HTMLInputElement): Promise<void> {
    try {
      await this.document.defaultView!.navigator.clipboard.writeText(this.link);
      this.copyStatus.set('Link copied.');
    } catch {
      input.focus();
      input.select();
      this.copyStatus.set('Link selected. Copy it to share.');
    }
  }

  protected change(action: 'join' | 'cancel'): void {
    const lobby = this.lobby();
    const deadline = this.deadline();
    if (this.busy() || lobby?.status !== 'Open' || (action === 'cancel') !== lobby.isOwner
      || !deadline || remainingUntil(deadline) <= 0) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.joinConflict.set(null);
    const change = this.guest && !lobby.guestName
      ? this.api.prepareGuest(this.id, this.displayName.trim()).pipe(switchMap(() => this.api.updateLobby(lobby, action)))
      : this.api.updateLobby(lobby, action);
    change.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: current => this.receive(current),
      error: (error: HttpErrorResponse) => {
        const conflict = gameStartConflict(error.error?.code);
        if (conflict) {
          this.joinConflict.set(conflict);
        } else if (error.status === 404) {
          this.showUnavailable(unavailableMessage);
        } else if (error.error?.code === 'InvalidGuestName') {
          this.error.set('Enter a display name from 1 to 32 characters.');
        } else if (error.status === 429) {
          this.error.set('Too many attempts. Try again in a minute.');
        } else if (error.status === 403) {
          this.error.set('This account cannot perform that action.');
        } else if (this.guest && (error.status === 0 || error.status >= 500)) {
          this.error.set('Could not confirm the join. Try again.');
        } else {
          this.refresh.next();
        }
      },
    });
  }

  private receive(current: PrivateLobby): void {
    if (this.unavailable() || current.revision < (this.lobby()?.revision ?? 0)) {
      return;
    }
    this.error.set(null);
    this.lobby.set(current);
    if (current.status !== 'Open') {
      this.joinConflict.set(null);
    }
    const deadline = current.status === 'Open'
      ? deadlineFromServer(current.expiresAt, current.serverTime, performance.now()) : null;
    this.deadline.set(deadline);
    this.deadlineElapsed.set(deadline !== null && remainingUntil(deadline) <= 0);
    if (current.gameId) {
      void this.router.navigate([this.guest ? '/guest/games' : '/games', current.gameId], { replaceUrl: true });
    }
  }

  private showUnavailable(message: string): void {
    this.unavailable.set(true);
    this.lobby.set(null);
    this.deadline.set(null);
    this.error.set(message);
  }
}

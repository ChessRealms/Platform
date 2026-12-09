import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, exhaustMap, finalize, switchMap, tap, timer } from 'rxjs';
import { GamesApi } from './games-api';
import { InvitationCountdown } from './invitation-countdown';
import { QuickPlaySearch, QuickPlayTicket } from './quick-play.models';
import { deadlineFromServer, ServerDeadline } from './server-deadline';

@Component({
  selector: 'cr-quick-play',
  imports: [InvitationCountdown, RouterLink],
  templateUrl: './quick-play.html',
  styleUrl: './quick-play.css',
})
export class QuickPlay {
  private readonly api = inject(GamesApi);
  private readonly router = inject(Router);
  private readonly window = inject(DOCUMENT).defaultView!;
  private readonly destroyRef = inject(DestroyRef);
  protected readonly ticket = signal<QuickPlayTicket | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly pendingJoin = signal<QuickPlaySearch | null>(null);
  protected readonly deadline = signal<ServerDeadline | null>(null);
  protected readonly waiting = computed(() => this.ticket()?.status === 'Waiting');
  protected readonly offer = computed(() => this.ticket()?.status === 'Offered' ? this.ticket()?.offer : null);
  private readonly followingId = computed(() => !this.busy() && (this.waiting() || this.offer()) ? this.ticket()!.id : null);

  constructor() {
    toObservable(this.followingId).pipe(
      switchMap(id => id ? this.follow(id) : EMPTY),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe();
    this.load();
  }

  protected load(): void {
    this.busy.set(true);
    this.error.set(null);
    this.api.currentQuickPlayTicket().pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => {
        this.show(ticket);
        this.loaded.set(true);
      },
      error: () => this.error.set('Could not load Quick Play. Try again.'),
    });
  }

  protected join(): void {
    if (this.busy() || this.waiting() || this.offer()) {
      return;
    }
    const search = this.pendingJoin() ?? {
      requestId: this.window.crypto.randomUUID(),
      previousTicketId: this.ticket()?.id ?? null,
    };
    this.pendingJoin.set(search);
    this.busy.set(true);
    this.error.set(null);
    this.api.joinQuickPlay(search).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => {
        this.pendingJoin.set(null);
        this.receive(ticket);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 403) {
          this.pendingJoin.set(null);
          this.error.set('Confirm your email to use Quick Play.');
        } else if (error.status === 409) {
          this.pendingJoin.set(null);
          this.loaded.set(false);
          this.error.set('The search changed. Refresh Quick Play to continue.');
        } else {
          this.error.set('Could not confirm the search. Retry to check the same request.');
        }
      },
    });
  }

  protected cancel(): void {
    const ticket = this.ticket();
    if (ticket?.status !== 'Waiting' || this.busy()) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.api.updateQuickPlay(ticket.id, 'cancel', ticket.offer?.id).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => this.receive(ticket),
      error: () => this.error.set('Could not confirm cancellation. Checking the search…'),
    });
  }

  protected respond(action: 'accept' | 'decline'): void {
    const offer = this.offer();
    if (!offer || offer.yourResponse || this.busy()) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.api.respondToQuickPlay(offer.id, action).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => this.receive(ticket),
      error: () => this.error.set('Could not confirm your response. Checking Quick Play…'),
    });
  }

  private follow(id: string) {
    let nextHeartbeat = 0;
    return timer(0, 2000).pipe(
      exhaustMap(() => {
        if (this.followingId() !== id) {
          return EMPTY;
        }
        const observed = this.ticket();
        const renew = this.waiting() && performance.now() >= nextHeartbeat;
        const request = renew ? this.api.updateQuickPlay(id, 'heartbeat') : this.api.quickPlayTicket(id);
        return request.pipe(
          tap(ticket => {
            if (this.followingId() === id && this.ticket() === observed) {
              if (renew) {
                nextHeartbeat = performance.now() + 15000;
              }
              this.receive(ticket);
            }
          }),
          catchError(() => {
            if (this.followingId() === id && this.ticket() === observed) {
              this.error.set('Could not reach Quick Play. Reconnecting…');
            }
            return EMPTY;
          }),
        );
      }),
    );
  }

  private receive(ticket: QuickPlayTicket): void {
    this.show(ticket);
    this.error.set(null);
    if (ticket.status === 'Matched' && ticket.gameId) {
      void this.router.navigate(['/games', ticket.gameId]);
    }
  }

  private show(ticket: QuickPlayTicket | null): void {
    this.ticket.set(ticket);
    const offer = this.offer();
    this.deadline.set(offer ? deadlineFromServer(offer.deadline, offer.serverTime, performance.now()) : null);
  }
}

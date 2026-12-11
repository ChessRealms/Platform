import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { catchError, concat, EMPTY, exhaustMap, filter, finalize, fromEvent, map, merge, of, switchMap, tap, timer } from 'rxjs';
import { GamesApi } from './games-api';
import { InvitationCountdown } from './invitation-countdown';
import { gameIdPattern } from './game.models';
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
  private readonly document = inject(DOCUMENT);
  private readonly window = this.document.defaultView!;
  private readonly destroyRef = inject(DestroyRef);
  private readonly updates = typeof BroadcastChannel === 'function' ? new BroadcastChannel('chessrealms.quick-play') : null;
  private readonly hidden = signal(this.document.hidden);
  private readonly refreshRequested = signal(false);
  private serverClock: { unixMs: number; monotonicMs: number } | null = null;
  protected readonly resumedAfterDecline = signal(false);
  protected readonly ticket = signal<QuickPlayTicket | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly pendingJoin = signal<QuickPlaySearch | null>(null);
  protected readonly deadline = signal<ServerDeadline | null>(null);
  protected readonly activeGameId = signal<string | null>(null);
  protected readonly waiting = computed(() => this.ticket()?.status === 'Waiting');
  protected readonly offer = computed(() => this.ticket()?.status === 'Offered' ? this.ticket()?.offer : null);
  private readonly followingId = computed(() => !this.busy() && (this.waiting() || this.offer()) ? this.ticket()!.id : null);

  constructor() {
    this.destroyRef.onDestroy(() => this.updates?.close());
    toObservable(this.followingId).pipe(
      switchMap(id => id ? this.follow(id) : EMPTY),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe();

    const declinedOffer = computed(() => {
      const ticket = this.ticket();
      return ticket?.status === 'Waiting' && ticket.offer?.status === 'Declined' ? ticket.offer.id : null;
    });
    toObservable(declinedOffer).pipe(
      switchMap(id => id ? concat(of(true), timer(2000).pipe(map(() => false))) : of(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(show => this.resumedAfterDecline.set(show));

    const indicateOffer = computed(() => this.hidden() && this.offer()?.yourResponse === null);
    effect(onCleanup => {
      if (indicateOffer()) {
        const original = this.document.title;
        const title = `Game found · ${original}`;
        this.document.title = title;
        onCleanup(() => {
          if (this.document.title === title) {
            this.document.title = original;
          }
        });
      }
    });

    const returnToTab = fromEvent(this.document, 'visibilitychange').pipe(
      tap(() => this.hidden.set(this.document.hidden)),
      filter(() => !this.hidden()),
    );
    merge(returnToTab, fromEvent(this.window, 'focus'), fromEvent(this.window, 'online'),
      this.updates ? fromEvent(this.updates, 'message') : EMPTY).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(() => this.refreshRequested.set(true));
    const canRefresh = computed(() => this.refreshRequested() && !this.busy());
    toObservable(canRefresh).pipe(filter(Boolean), takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.refreshRequested.set(false);
      this.load(this.waiting() || !!this.offer());
    });
    this.load();
  }

  protected load(followMatch = false): void {
    if (this.busy()) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    this.api.currentQuickPlayTicket(time => {
      const unixMs = time === null ? NaN : Number(time);
      if (Number.isSafeInteger(unixMs) && unixMs > 0) {
        this.serverClock = { unixMs, monotonicMs: performance.now() };
      }
    }).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => {
        if (followMatch) {
          this.receive(ticket);
        } else {
          this.show(ticket);
        }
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
      requestId: this.newSearchId(),
      previousTicketId: this.ticket()?.id ?? null,
    };
    this.pendingJoin.set(search);
    this.activeGameId.set(null);
    this.busy.set(true);
    this.error.set(null);
    this.api.joinQuickPlay(search).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => {
        this.pendingJoin.set(null);
        this.receiveChange(ticket);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 403) {
          this.pendingJoin.set(null);
          this.error.set('Confirm your email to use Quick Play.');
        } else if (error.error?.code === 'AlreadyPlaying' && gameIdPattern.test(error.error.gameId)) {
          this.pendingJoin.set(null);
          this.activeGameId.set(error.error.gameId);
          this.error.set('You already have an active game.');
        } else if (error.status === 409) {
          this.pendingJoin.set(null);
          this.loaded.set(false);
          this.error.set(error.error?.code === 'QuickPlayJoinExpired'
            ? 'The search request expired. Refresh Quick Play to continue.'
            : 'The search changed. Refresh Quick Play to continue.');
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
    this.api.updateQuickPlay(ticket.id, 'cancel', ticket.observedOfferId ?? ticket.offer?.id).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: ticket => this.receiveChange(ticket),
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
      next: ticket => this.receiveChange(ticket),
      error: () => this.error.set('Could not confirm your response. Checking Quick Play…'),
    });
  }

  private newSearchId(): string {
    const now = this.serverClock
      ? Math.floor(this.serverClock.unixMs + performance.now() - this.serverClock.monotonicMs)
      : Date.now();
    const bytes = this.window.crypto.getRandomValues(new Uint8Array(16));
    const fields = new DataView(bytes.buffer);
    // UUIDv7 uses the first 48 bits for Unix milliseconds in network byte order.
    fields.setUint16(0, now / 0x1_0000_0000);
    fields.setUint32(2, now);
    bytes[6] = (bytes[6] & 0x0f) | 0x70;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
    return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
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
        const request = renew ? this.api.updateQuickPlay(id, 'heartbeat').pipe(
          switchMap(ticket => ticket.status === 'Waiting' || ticket.status === 'Offered'
            ? of(ticket) : this.api.currentQuickPlayTicket()),
        ) : this.api.currentQuickPlayTicket();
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

  private receiveChange(ticket: QuickPlayTicket): void {
    this.updates?.postMessage(null);
    this.receive(ticket);
  }

  private receive(ticket: QuickPlayTicket | null): void {
    this.show(ticket);
    this.error.set(null);
    if (ticket?.status === 'Matched' && ticket.gameId) {
      void this.router.navigate(['/games', ticket.gameId]);
    }
  }

  private show(ticket: QuickPlayTicket | null): void {
    this.activeGameId.set(null);
    this.ticket.set(ticket);
    const offer = this.offer();
    this.deadline.set(offer ? deadlineFromServer(offer.deadline, offer.serverTime, performance.now()) : null);
  }
}

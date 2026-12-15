import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { computed, DestroyRef, effect, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { isActive, Router } from '@angular/router';
import {
  catchError, concat, EMPTY, exhaustMap, filter, finalize, fromEvent, map, merge, of, skip,
  Subject, switchMap, takeUntil, tap, timer,
} from 'rxjs';
import { createGameRequestId } from './game-request-id';
import { GamesApi } from './games-api';
import { gameIdPattern } from './game.models';
import { QuickPlaySearch, QuickPlayTicket } from './quick-play.models';
import { deadlineFromServer, remainingUntil, ServerDeadline } from './server-deadline';

function whenElapsed(deadline: ServerDeadline | null) {
  return deadline ? timer(Math.max(0, Math.ceil(remainingUntil(deadline)))).pipe(map(() => deadline)) : EMPTY;
}

@Injectable()
export class QuickPlaySession {
  private readonly api = inject(GamesApi);
  private readonly router = inject(Router);
  readonly onGamesPage = isActive('/games', this.router, { paths: 'exact', queryParams: 'ignored' });
  private readonly document = inject(DOCUMENT);
  private readonly window = this.document.defaultView!;
  private readonly destroyRef = inject(DestroyRef);
  private readonly updates = typeof BroadcastChannel === 'function' ? new BroadcastChannel('chessrealms.quick-play') : null;
  private readonly hidden = signal(this.document.hidden);
  private readonly refreshRequested = signal(false);
  private readonly reading = signal(false);
  private readonly cancelRead = new Subject<void>();
  private readonly submitting = signal(false);
  // A passive tab can show the offer without redirecting when another tab accepts.
  private followedTicket: string | null = null;
  private missingTicket: string | null = null;
  private serverClock: { unixMs: number; monotonicMs: number } | null = null;
  readonly resumedAfterDecline = signal(false);
  readonly ticket = signal<QuickPlayTicket | null>(null);
  readonly error = signal<string | null>(null);
  readonly busy = computed(() => this.reading() || this.submitting());
  readonly loaded = signal(false);
  readonly pendingJoin = signal<QuickPlaySearch | null>(null);
  readonly deadline = signal<ServerDeadline | null>(null);
  readonly cooldown = signal<ServerDeadline | null>(null);
  readonly activeGameId = signal<string | null>(null);
  readonly waiting = computed(() => this.ticket()?.status === 'Waiting');
  readonly offer = computed(() => this.ticket()?.status === 'Offered' ? this.ticket()?.offer : null);
  private readonly elapsedDeadline = toSignal(toObservable(this.deadline).pipe(switchMap(whenElapsed)));
  readonly canRespond = computed(() => {
    const deadline = this.deadline();
    return this.offer()?.yourResponse === null && !this.submitting()
      && !!deadline && deadline !== this.elapsedDeadline() && remainingUntil(deadline) > 0;
  });
  private readonly followingId = computed(() => !this.busy() && (this.waiting() || this.offer()) ? this.ticket()!.id : null);

  constructor() {
    this.destroyRef.onDestroy(() => this.updates?.close());
    toObservable(this.cooldown).pipe(
      switchMap(whenElapsed),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(deadline => {
      if (this.cooldown() === deadline) {
        this.cooldown.set(null);
      }
    });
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

    const indicateOffer = computed(() => this.hidden() && this.canRespond());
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
    const listOpened = toObservable(this.onGamesPage).pipe(skip(1), filter(open => open));
    merge(listOpened, returnToTab, fromEvent(this.window, 'focus'), fromEvent(this.window, 'online'),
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

  load(followMatch = false): void {
    if (this.busy()) {
      return;
    }
    this.reading.set(true);
    this.error.set(null);
    this.api.readQuickPlay().pipe(
      takeUntil(this.cancelRead),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.reading.set(false)),
    ).subscribe({
      next: ({ ticket, serverTime, cooldownUntil }) => {
        this.updateTiming(serverTime, cooldownUntil);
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

  join(): void {
    if (this.busy() || this.waiting() || this.offer() || (this.cooldown() && !this.pendingJoin())) {
      return;
    }
    const search = this.pendingJoin() ?? {
      requestId: this.newSearchId(),
      previousTicketId: this.ticket()?.id ?? null,
    };
    this.pendingJoin.set(search);
    this.activeGameId.set(null);
    this.submitting.set(true);
    this.error.set(null);
    this.api.joinQuickPlay(search).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.submitting.set(false)),
    ).subscribe({
      next: ticket => {
        this.pendingJoin.set(null);
        this.receiveChange(ticket);
      },
      error: (error: HttpErrorResponse) => {
        if (error.status === 429 && error.error?.code === 'QuickPlayCooldown') {
          this.pendingJoin.set(null);
          this.updateTiming(error.headers?.get('X-Quick-Play-Server-Time') ?? null, error.error.cooldownUntil);
          if (!this.cooldown()) {
            this.refreshRequested.set(true);
          }
          this.updates?.postMessage(null);
        } else if (error.status === 403) {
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

  cancel(): void {
    const ticket = this.ticket();
    if (ticket?.status !== 'Waiting' || this.busy()) {
      return;
    }
    this.submitting.set(true);
    this.error.set(null);
    this.api.updateQuickPlay(ticket.id, 'cancel', ticket.observedOfferId ?? ticket.offer?.id).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.submitting.set(false)),
    ).subscribe({
      next: ticket => this.receiveChange(ticket),
      error: () => this.error.set('Could not confirm cancellation. Checking the search…'),
    });
  }

  respond(action: 'accept' | 'decline'): void {
    const offer = this.offer();
    const deadline = this.deadline();
    // A background tab can resume before its expiry timer runs.
    if (!offer || !this.canRespond() || !deadline || remainingUntil(deadline) <= 0) {
      return;
    }
    this.submitting.set(true);
    // A focus refresh must not block a response or overwrite it with an older snapshot.
    this.cancelRead.next();
    this.error.set(null);
    if (action === 'accept') {
      this.followedTicket = this.ticket()!.id;
    }
    this.api.respondToQuickPlay(offer.id, action).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.submitting.set(false)),
    ).subscribe({
      next: ticket => {
        this.receiveChange(ticket);
        if (action === 'decline') {
          this.refreshRequested.set(true);
        }
      },
      error: () => this.error.set('Could not confirm your response. Checking Quick Play…'),
    });
  }

  private newSearchId(): string {
    const now = this.serverClock
      ? Math.floor(this.serverClock.unixMs + performance.now() - this.serverClock.monotonicMs)
      : Date.now();
    return createGameRequestId(this.window.crypto, now);
  }

  private updateTiming(serverTime: string | null, cooldownUntil: string | null): void {
    const unixMs = Number(serverTime);
    if (!Number.isSafeInteger(unixMs) || unixMs <= 0) {
      return;
    }
    const receivedAt = performance.now();
    this.serverClock = { unixMs, monotonicMs: receivedAt };
    const deadline = cooldownUntil ? Date.parse(cooldownUntil) : NaN;
    this.cooldown.set(cooldownUntil && deadline > unixMs
      ? { expiresAt: cooldownUntil, monotonicAt: receivedAt + (deadline - unixMs) } : null);
  }

  private follow(id: string) {
    let nextHeartbeat = 0;
    return timer(0, 2000).pipe(
      exhaustMap(() => {
        if (this.followingId() !== id) {
          return EMPTY;
        }
        const observed = this.ticket();
        // Only My games renews presence. Other routes still observe any reservation
        // made before the ticket expires, including its full response window.
        const renew = this.onGamesPage() && this.waiting() && id !== this.missingTicket
          && performance.now() >= nextHeartbeat;
        const request = renew ? this.api.updateQuickPlay(id, 'heartbeat').pipe(
          catchError((error: HttpErrorResponse) => {
            if (error.status !== 404) {
              throw error;
            }
            // Retention ended. Retry the current-state read even if it fails once.
            this.missingTicket = id;
            return of(null);
          }),
          switchMap(ticket => ticket?.status === 'Waiting' || ticket?.status === 'Offered'
            ? of({ ticket, serverTime: null, cooldownUntil: null }) : this.api.readQuickPlay()),
        ) : this.api.readQuickPlay();
        return request.pipe(
          tap(({ ticket, serverTime, cooldownUntil }) => {
            if (this.followingId() === id && this.ticket() === observed) {
              if (renew) {
                nextHeartbeat = performance.now() + 15000;
              }
              this.updateTiming(serverTime, cooldownUntil);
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
    const followMatch = this.onGamesPage() || this.followedTicket === ticket?.id;
    this.show(ticket);
    this.error.set(null);
    if (followMatch && ticket?.status === 'Matched' && ticket.gameId) {
      void this.router.navigate(['/games', ticket.gameId]);
    }
  }

  private show(ticket: QuickPlayTicket | null): void {
    this.activeGameId.set(null);
    if (ticket && this.pendingJoin()?.requestId === ticket.id) {
      this.pendingJoin.set(null);
    }
    if (ticket?.status !== 'Waiting' && ticket?.status !== 'Offered') {
      this.followedTicket = null;
    } else if (this.onGamesPage()) {
      this.followedTicket = ticket.id;
    }
    const previousOffer = this.offer();
    this.ticket.set(ticket);
    const offer = this.offer();
    const next = offer ? deadlineFromServer(offer.deadline, offer.serverTime, performance.now()) : null;
    const current = this.deadline();
    // Keep the latest server timestamp, but never extend this offer because a read arrived late.
    if (current && next && previousOffer?.id === offer?.id) {
      next.monotonicAt = Math.min(current.monotonicAt, next.monotonicAt);
    }
    this.deadline.set(next);
  }
}

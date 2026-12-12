import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { catchError, EMPTY, expand, filter, finalize, map, merge, Observable, Subject, switchMap, tap, timer, toArray } from 'rxjs';
import { GameLiveUpdates } from './game-live-updates';
import { GameListItem } from './game.models';
import { GamesApi } from './games-api';
import { deadlineFromServer, ServerDeadline } from './server-deadline';

const filters = [
  { status: 'Pending', label: 'Invitations', empty: 'No pending invitations.' },
  { status: 'Active', label: 'Active', empty: 'No active games.' },
  { status: 'Finished', label: 'Finished', empty: 'No finished games.' },
  { status: 'ClosedInvitations', label: 'Closed invitations', empty: 'No closed invitations.' },
] as const;

type FilterOption = (typeof filters)[number];
type GameRow = GameListItem & { deadline: ServerDeadline | null };
type ListPage = { items: readonly GameRow[]; nextCursor: string | null };
type WindowBoundary = Pick<GameRow, 'createdAt' | 'id'>;
type ListWindow = ListPage & { boundary?: WindowBoundary };
type ListRequest = { before: string | null; preserveWindow?: true };
const fallbackInterval = 30_000;

@Injectable()
export class MyGamesListState {
  private readonly api = inject(GamesApi);
  private readonly live = inject(GameLiveUpdates);
  private readonly destroyRef = inject(DestroyRef);
  private readonly requests = new Subject<ListRequest>();
  private readonly selection = signal<FilterOption>(filters[0]);
  private readonly visibleWindow = signal<ListWindow>({ items: [], nextCursor: null });
  private readonly pending = signal(false);
  private readonly requestError = signal<string | null>(null);
  private refreshPending = false;
  private serverClock: { unixMs: number; monotonicMs: number } | null = null;

  readonly filters = filters;
  readonly filter = this.selection.asReadonly();
  readonly items = computed(() => this.visibleWindow().items);
  readonly hasMore = computed(() => !!this.visibleWindow().nextCursor);
  readonly loading = this.pending.asReadonly();
  readonly error = this.requestError.asReadonly();
  private readonly nextExpiry = computed(() => this.items().reduce(
    (earliest, item) => Math.min(earliest, item.deadline?.monotonicAt ?? Infinity), Infinity));

  constructor() {
    this.requests.pipe(
      switchMap(request => {
        this.pending.set(true);
        this.requestError.set(null);
        const current = this.visibleWindow();
        const window = request.preserveWindow ? this.readWindow(current.boundary) : this.readPage(request.before).pipe(
          map(page => request.before ? appendPage(current, page) : startWindow(page)),
        );
        return window.pipe(
          tap(result => this.visibleWindow.set(result)),
          catchError(() => {
            this.requestError.set('Could not load your games. Try again.');
            return EMPTY;
          }),
          finalize(() => {
            this.pending.set(false);
            // A refresh queued during this read runs after any synchronous replacement has started.
            if (this.refreshPending) {
              queueMicrotask(() => {
                if (this.refreshPending && !this.loading() && !this.destroyRef.destroyed) {
                  this.invalidate();
                }
              });
            }
          }),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe();
    this.refresh();

    const expiry = toObservable(this.nextExpiry).pipe(switchMap(at => Number.isFinite(at)
      ? timer(Math.max(0, Math.ceil(at - performance.now())) + 50) : EMPTY));
    merge(this.live.watchMyGames(), expiry, timer(fallbackInterval, fallbackInterval)).pipe(
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(() => this.invalidate());
  }

  selectFilter(filter: FilterOption): void {
    if (filter !== this.selection()) {
      this.selection.set(filter);
      this.refresh();
    }
  }

  refresh(): void {
    this.refreshPending = false;
    this.visibleWindow.set({ items: [], nextCursor: null });
    this.requests.next({ before: null });
  }

  loadMore(): void {
    const before = this.visibleWindow().nextCursor;
    if (before && !this.loading()) {
      this.requests.next({ before });
    }
  }

  currentServerTime(): number {
    return this.serverClock
      ? Math.floor(this.serverClock.unixMs + performance.now() - this.serverClock.monotonicMs)
      : Date.now();
  }

  private invalidate(): void {
    if (this.loading()) {
      this.refreshPending = true;
      return;
    }
    this.refreshPending = false;
    this.requests.next({ before: null, preserveWindow: true });
  }

  private readPage(before: string | null): Observable<ListPage> {
    return this.api.list(this.filter().status, before).pipe(map(page => {
      const receivedAt = performance.now();
      const unixMs = Date.parse(page.serverTime);
      if (Number.isFinite(unixMs)) {
        this.serverClock = { unixMs, monotonicMs: receivedAt };
      }
      return {
        items: page.items.map(item => ({
          ...item,
          deadline: item.status === 'Pending'
            ? deadlineFromServer(item.invitationExpiresAt, page.serverTime, receivedAt) : null,
        })),
        nextCursor: page.nextCursor,
      };
    }));
  }

  private readWindow(boundary: WindowBoundary | undefined): Observable<ListWindow> {
    const firstPage = this.readPage(null);
    if (!boundary) {
      return firstPage.pipe(map(startWindow));
    }

    return firstPage.pipe(
      expand(page => {
        const last = page.items.at(-1);
        return last && page.nextCursor && comesBefore(last, boundary) ? this.readPage(page.nextCursor) : EMPTY;
      }, 1),
      toArray(),
      filter(pages => pages.length > 0),
      map(pages => {
        const fetched = combinePages(pages);
        const items = fetched.items.filter(row => !comesBefore(boundary, row));
        const last = items.at(-1);
        if (!last) {
          return startWindow(pages[0]);
        }

        // The part of the final response below the visible boundary still belongs to Load more.
        const hasOlder = items.length < fetched.items.length || fetched.nextCursor !== null;
        return { items, nextCursor: hasOlder ? last.id : null, boundary };
      }),
    );
  }
}

function startWindow(page: ListPage): ListWindow {
  return { ...page, boundary: page.items.at(-1) };
}

function appendPage(current: ListWindow, page: ListPage): ListWindow {
  const oldest = page.items.at(-1);
  const boundary = oldest && (!current.boundary || comesBefore(current.boundary, oldest)) ? oldest : current.boundary;
  return { ...combinePages([current, page]), boundary };
}

function combinePages(pages: readonly ListPage[]): ListPage {
  const items = new Map<string, GameRow>();
  for (const page of pages) {
    for (const item of page.items) {
      items.set(item.id, item);
    }
  }
  return { items: [...items.values()], nextCursor: pages.at(-1)?.nextCursor ?? null };
}

function comesBefore(row: WindowBoundary, boundary: WindowBoundary): boolean {
  // The API orders by UTC creation time (null last), then by UUID, both descending.
  // Compare the timestamp strings to preserve PostgreSQL precision below a millisecond.
  const rowTime = row.createdAt?.replace(/(?:Z|\+00:00)$/, '') ?? '';
  const boundaryTime = boundary.createdAt?.replace(/(?:Z|\+00:00)$/, '') ?? '';
  return rowTime > boundaryTime || (rowTime === boundaryTime && row.id > boundary.id);
}

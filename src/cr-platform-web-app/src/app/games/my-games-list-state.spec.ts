import { TestBed } from '@angular/core/testing';
import { NEVER, Observable, of, Subject } from 'rxjs';
import { vi } from 'vitest';
import { GameLiveUpdates } from './game-live-updates';
import { GameListItem, GameListPage } from './game.models';
import { GamesApi } from './games-api';
import { MyGamesListState } from './my-games-list-state';

describe('MyGamesListState', () => {
  const serverTime = '2026-01-01T00:00:00Z';
  const active: GameListItem = {
    id: 'first', opponentId: 'opponent', opponentName: 'Rook', opponentIsGuest: false,
    color: 'White', status: 'Active', createdAt: null, invitationExpiresAt: null,
    isYourTurn: true, winner: null, endReason: null, isLobby: false, timeControl: null,
  };

  afterEach(() => vi.useRealTimers());

  function open(list: GamesApi['list'], updates: Observable<null> = NEVER) {
    TestBed.configureTestingModule({
      providers: [
        MyGamesListState, { provide: GamesApi, useValue: { list } },
        { provide: GameLiveUpdates, useValue: { watchMyGames: () => updates } },
      ],
    });
    return TestBed.inject(MyGamesListState);
  }

  function history(count: number): GameListItem[] {
    return Array.from({ length: count }, (_, index) => ({
      ...active,
      id: `game-${index + 1}`,
      createdAt: new Date(Date.parse(serverTime) - index * 1000).toISOString(),
    }));
  }

  function listActiveHistory(current: () => readonly GameListItem[]) {
    return vi.fn<GamesApi['list']>((status, before) => {
      const rows = status === 'Active' ? current() : [];
      const start = before ? rows.findIndex(item => item.id === before) + 1 : 0;
      const items = before && !start ? [] : rows.slice(start, start + 20);
      const nextCursor = start + items.length < rows.length ? items.at(-1)?.id ?? null : null;
      return of({ items, nextCursor, serverTime });
    });
  }

  function ids(rows: readonly GameListItem[]): string[] {
    return rows.map(row => row.id);
  }

  it('shows only newly matching rows across successive refreshes and loads older history on demand', () => {
    const original = history(100);
    const addedFirst = { ...active, id: 'first addition', createdAt: '2026-01-01T00:00:01Z' };
    const addedSecond = { ...active, id: 'second addition', createdAt: '2026-01-01T00:00:02Z' };
    let rows = original;
    const list = listActiveHistory(() => rows);
    const updates = new Subject<null>();
    const state = open(list, updates);

    state.selectFilter(state.filters[1]);
    expect(ids(state.items())).toEqual(ids(original.slice(0, 20)));

    rows = [addedFirst, ...rows];
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(rows.slice(0, 21)));

    rows = [addedSecond, ...rows];
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(rows.slice(0, 22)));

    state.loadMore();
    expect(list).toHaveBeenLastCalledWith('Active', original[19].id);
    expect(ids(state.items())).toEqual(ids(rows.slice(0, 42)));

    const addedThird = { ...active, id: 'third addition', createdAt: '2026-01-01T00:00:03Z' };
    rows = [addedThird, ...rows];
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(rows.slice(0, 43)));
  });

  it('keeps the unseen tail of the final response behind Load more after the boundary leaves the filter', () => {
    const original = history(21);
    let rows = original;
    const list = listActiveHistory(() => rows);
    const updates = new Subject<null>();
    const state = open(list, updates);
    state.selectFilter(state.filters[1]);

    rows = original.filter(item => item.id !== original[19].id);
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(original.slice(0, 19)));
    expect(state.hasMore()).toBe(true);

    // An item can reenter this filter at its original position while the window is still open.
    rows = original;
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(original.slice(0, 20)));

    rows = original.filter(item => item.id !== original[19].id);
    updates.next(null);
    state.loadMore();
    expect(list).toHaveBeenLastCalledWith('Active', original[18].id);
    expect(ids(state.items())).toEqual(ids(rows));
    expect(state.hasMore()).toBe(false);
  });

  it('opens the first current page when none of the previously visible window remains', () => {
    let rows = history(45);
    const updates = new Subject<null>();
    const state = open(listActiveHistory(() => rows), updates);
    state.selectFilter(state.filters[1]);

    rows = rows.slice(20);
    updates.next(null);
    expect(ids(state.items())).toEqual(ids(rows.slice(0, 20)));
    expect(state.hasMore()).toBe(true);

    state.loadMore();
    expect(ids(state.items())).toEqual(ids(rows));
    expect(state.hasMore()).toBe(false);
  });

  it('opens the new filter from the first page and discards pending reads for the old filter', async () => {
    const nextPage = new Subject<GameListPage>();
    const refreshed = new Subject<GameListPage>();
    const updates = new Subject<null>();
    const list = vi.fn<GamesApi['list']>()
      .mockReturnValueOnce(of({ items: [], nextCursor: null, serverTime }))
      .mockReturnValueOnce(of({ items: [active], nextCursor: active.id, serverTime }))
      .mockReturnValueOnce(nextPage)
      .mockReturnValueOnce(refreshed);
    const state = open(list, updates);

    state.selectFilter(state.filters[1]);
    expect(state.items()).toHaveLength(1);
    expect(state.hasMore()).toBe(true);

    state.loadMore();
    state.loadMore();
    expect(list.mock.calls).toEqual([['Pending', null], ['Active', null], ['Active', active.id]]);
    expect(state.loading()).toBe(true);

    updates.next(null);
    state.selectFilter(state.filters[2]);
    expect(list).toHaveBeenLastCalledWith('Finished', null);
    expect(state.items()).toEqual([]);
    expect(state.hasMore()).toBe(false);
    expect(state.loading()).toBe(true);
    expect(nextPage.observed).toBe(false);
    nextPage.next({ items: [{ ...active, id: 'stale' }], nextCursor: 'stale', serverTime });
    expect(state.items()).toEqual([]);
    expect(state.hasMore()).toBe(false);

    refreshed.next({ items: [{ ...active, id: 'updated' }], nextCursor: null, serverTime });
    refreshed.complete();
    await Promise.resolve();
    expect(state.items().map(item => item.id)).toEqual(['updated']);
    expect(state.loading()).toBe(false);
    expect(list).toHaveBeenCalledTimes(4);
  });

  it('revalidates through the oldest loaded row when events arrive during pagination', async () => {
    const newest = { ...active, id: 'd', createdAt: serverTime };
    const second = { ...active, id: 'c', createdAt: serverTime };
    const third = { ...active, id: 'b', createdAt: serverTime };
    const oldest = { ...active, id: 'a', createdAt: null };
    const added = { ...active, id: 'e', createdAt: serverTime };
    const updates = new Subject<null>();
    const nextPage = new Subject<GameListPage>();
    const lastPage = new Subject<GameListPage>();
    const list = vi.fn<GamesApi['list']>()
      .mockReturnValueOnce(of({ items: [], nextCursor: null, serverTime }))
      .mockReturnValueOnce(of({ items: [newest, second], nextCursor: second.id, serverTime }))
      .mockReturnValueOnce(nextPage)
      .mockReturnValueOnce(of({ items: [added, newest], nextCursor: newest.id, serverTime }))
      .mockReturnValueOnce(of({ items: [second, third], nextCursor: third.id, serverTime }))
      .mockReturnValueOnce(lastPage);
    const state = open(list, updates);

    state.selectFilter(state.filters[1]);
    state.loadMore();
    updates.next(null);
    updates.next(null);
    expect(list).toHaveBeenCalledTimes(3);

    nextPage.next({ items: [third, oldest], nextCursor: oldest.id, serverTime });
    nextPage.complete();
    await Promise.resolve();
    expect(list.mock.calls.slice(3)).toEqual([['Active', null], ['Active', newest.id], ['Active', third.id]]);
    expect(state.items().map(item => item.id)).toEqual(['d', 'c', 'b', 'a']);

    lastPage.next({ items: [oldest], nextCursor: null, serverTime });
    lastPage.complete();
    expect(state.items().map(item => item.id)).toEqual(['e', 'd', 'c', 'b', 'a']);
    expect(state.hasMore()).toBe(false);
  });

  it('reloads an expired invitation using server time without a live event', () => {
    vi.useFakeTimers();
    vi.setSystemTime(Date.parse(serverTime) + 20 * 60_000);
    const list = vi.fn<GamesApi['list']>()
      .mockReturnValueOnce(of({
        items: [{ ...active, status: 'Pending', invitationExpiresAt: '2026-01-01T00:00:01Z' }],
        nextCursor: null, serverTime,
      }))
      .mockReturnValueOnce(of({ items: [], nextCursor: null, serverTime: '2026-01-01T00:00:01Z' }));
    const state = open(list);
    TestBed.tick();

    vi.advanceTimersByTime(999);
    expect(state.items()).toHaveLength(1);
    expect(list).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(51);
    expect(list.mock.calls).toEqual([['Pending', null], ['Pending', null]]);
    expect(state.items()).toEqual([]);
  });
});

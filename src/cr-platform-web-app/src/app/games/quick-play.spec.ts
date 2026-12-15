import { TestBed } from '@angular/core/testing';
import { HttpHeaders } from '@angular/common/http';
import { provideRouter, Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { GamesApi } from './games-api';
import { QuickPlay } from './quick-play';
import { QuickPlayState, QuickPlayTicket } from './quick-play.models';

describe('QuickPlay', () => {
  const matched: QuickPlayTicket = {
    id: 'old-ticket', status: 'Matched', enqueuedAt: '2026-01-01T00:00:00Z',
    expiresAt: '2026-01-01T00:00:45Z', gameId: 'matched-game', offer: null,
  };
  const offered: QuickPlayTicket = {
    ...matched, status: 'Offered', gameId: null, offer: {
      id: 'ready-check', status: 'Pending', deadline: '2026-01-01T00:00:20Z',
      serverTime: '2026-01-01T00:00:00Z', yourResponse: null,
    },
  };

  const state = (ticket: QuickPlayTicket | null, serverTime: string | null = null, cooldownUntil: string | null = null) =>
    ({ ticket, serverTime, cooldownUntil });

  const waiting: QuickPlayTicket = { ...matched, status: 'Waiting', gameId: null };
  const api = {
    readQuickPlay: vi.fn(),
    joinQuickPlay: vi.fn(),
    respondToQuickPlay: vi.fn(),
    updateQuickPlay: vi.fn(),
  };

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: 'games', children: [] }, { path: 'home', children: [] }])],
    }).overrideComponent(QuickPlay, {
      remove: { providers: [GamesApi] },
      add: { providers: [{ provide: GamesApi, useValue: api }] },
    });
    await TestBed.inject(Router).navigateByUrl('/games');
  });

  function open(current: QuickPlayTicket | null, join = vi.fn(), respond = vi.fn(),
    read = vi.fn(() => of(state(current))), update = vi.fn()) {
    api.readQuickPlay = read;
    api.joinQuickPlay = join;
    api.respondToQuickPlay = respond;
    api.updateQuickPlay = update;
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(QuickPlay);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const click = (label: string) => {
      [...root.querySelectorAll('button')].find(button => button.textContent?.trim() === label)!.click();
      fixture.detectChanges();
    };
    return { root, navigate, click, fixture };
  }

  it('retries the same search key after an ambiguous response', () => {
    const join = vi.fn().mockReturnValueOnce(throwError(() => ({ status: 0 }))).mockReturnValueOnce(of(matched));
    const page = open(null, join);
    page.click('Find game · 5+0');
    expect(page.root.textContent).toContain('Could not confirm the search');
    page.click('Retry search');
    expect(join.mock.calls[0][0]).toEqual(join.mock.calls[1][0]);
    expect(join.mock.calls[0][0].requestId).toMatch(/^[\da-f]{8}-[\da-f]{4}-7[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/);
    expect(page.navigate).toHaveBeenCalledExactlyOnceWith(['/games', 'matched-game']);
  });

  it('uses the server clock for new IDs and requires a fresh click after an expired join', () => {
    const serverTime = Date.UTC(2026, 0, 1);
    const read = vi.fn(() => of(state(null, String(serverTime))));
    const join = vi.fn().mockReturnValueOnce(throwError(() => ({ status: 409, error: { code: 'QuickPlayJoinExpired' } })))
      .mockReturnValueOnce(of(matched));
    const page = open(null, join, vi.fn(), read);
    page.click('Find game · 5+0');
    const oldId: string = join.mock.calls[0][0].requestId;
    expect(Math.abs(Number.parseInt(oldId.replaceAll('-', '').slice(0, 12), 16) - serverTime)).toBeLessThan(1_000);
    expect(page.root.textContent).toContain('The search request expired');
    page.click('Try again');
    expect(join).toHaveBeenCalledTimes(1);
    page.click('Find game · 5+0');
    expect(join.mock.calls[1][0].requestId).not.toBe(oldId);
  });

  it('offers the last match on reopen and uses its ticket as the next search baseline', () => {
    const join = vi.fn().mockReturnValue(throwError(() => ({ status: 0 })));
    const page = open(matched, join);
    expect(page.navigate).not.toHaveBeenCalled();
    expect(page.root.querySelector('a')?.getAttribute('href')).toBe('/games/matched-game');
    page.click('Find game · 5+0');
    expect(join.mock.calls[0][0].previousTicketId).toBe('old-ticket');
  });

  it.each([
    ['Accept game', 'accept'],
    ['Decline and leave', 'decline'],
  ])('keeps %s actionable during a delayed focus refresh', (label, action) => {
    const delayed = new Subject<QuickPlayState>();
    const answer = new Subject<QuickPlayTicket>();
    const read = vi.fn().mockReturnValueOnce(of(state(offered)))
      .mockReturnValueOnce(delayed).mockReturnValue(of(state(null)));
    const respond = vi.fn(() => answer);
    const page = open(offered, vi.fn(), respond, read);
    const button = [...page.root.querySelectorAll('button')].find(b => b.textContent?.trim() === label)!;
    expect(button.disabled).toBe(false);
    window.dispatchEvent(new Event('focus'));
    page.fixture.detectChanges();
    expect(read).toHaveBeenCalledTimes(2);
    expect(delayed.observed).toBe(true);
    expect(page.root.textContent).toContain('Game found');
    expect(button.disabled).toBe(false);
    page.click(label);
    page.click(label);
    expect(respond).toHaveBeenCalledExactlyOnceWith(offered.offer!.id, action);
    expect(delayed.observed).toBe(false);
    answer.next(action === 'accept'
      ? { ...offered, offer: { ...offered.offer!, yourResponse: 'Accepted' } }
      : { ...offered, status: 'Cancelled', offer: null });
    answer.complete();
    page.fixture.detectChanges();
    delayed.next(state(offered));
    delayed.complete();
    page.fixture.detectChanges();
    expect(page.root.textContent).not.toContain('Game found');
    if (action === 'accept') {
      expect(page.root.textContent).toContain('Waiting for opponent');
    }
  });

  it('updates the server timestamp without extending the same offer on a delayed read', () => {
    vi.useFakeTimers();
    try {
      const first = { ...offered, offer: { ...offered.offer!, deadline: '2026-01-01T00:00:20.0000001Z' } };
      const delayed = new Subject<QuickPlayState>();
      const read = vi.fn().mockReturnValueOnce(of(state(first))).mockReturnValue(delayed);
      const page = open(first, vi.fn(), vi.fn(), read);
      vi.advanceTimersByTime(2000);
      delayed.next(state(offered));
      page.fixture.detectChanges();
      const time = page.root.querySelector('time')!;
      expect(time.dateTime).toBe(offered.offer!.deadline);
      expect(time.textContent).toBe('Expires in 0:18');
    } finally {
      vi.useRealTimers();
    }
  });

  it('blocks both responses at zero while offline and enables the next offer after reconnect', () => {
    vi.useFakeTimers();
    try {
      const read = vi.fn().mockReturnValueOnce(of(state(offered)))
        .mockReturnValue(throwError(() => ({ status: 0 })));
      const respond = vi.fn().mockReturnValue(of(matched));
      const page = open(offered, vi.fn(), respond, read);
      const actions = [...page.root.querySelectorAll('button')];
      vi.advanceTimersByTime(19_999);
      page.fixture.detectChanges();
      expect(actions.map(button => button.disabled)).toEqual([false, false]);

      vi.advanceTimersByTime(1);
      page.fixture.detectChanges();
      expect(page.root.querySelector('time')?.textContent).toBe('Expires in 0:00');
      expect(actions.map(button => button.disabled)).toEqual([true, true]);
      page.click('Accept game');
      page.click('Decline and leave');
      expect(respond).not.toHaveBeenCalled();

      read.mockReturnValue(of(state(offered)));
      vi.advanceTimersByTime(2000);
      page.fixture.detectChanges();
      expect(page.root.querySelector('time')?.textContent).toBe('Expires in 0:00');
      expect(actions.map(button => button.disabled)).toEqual([true, true]);

      read.mockReturnValue(of(state({ ...offered, offer: { ...offered.offer!, id: 'next-offer' } })));
      window.dispatchEvent(new Event('online'));
      page.fixture.detectChanges();
      page.click('Accept game');
      expect(respond).toHaveBeenCalledExactlyOnceWith('next-offer', 'accept');
    } finally {
      vi.useRealTimers();
    }
  });

  it('rechecks the deadline on click when the tab resumes before the expiry timer runs', () => {
    const respond = vi.fn().mockReturnValue(of(matched));
    const page = open(offered, vi.fn(), respond);
    const clock = vi.spyOn(performance, 'now').mockReturnValue(performance.now() + 20_000);
    try {
      page.click('Accept game');
      expect(respond).not.toHaveBeenCalled();
    } finally {
      clock.mockRestore();
    }
  });

  it('honours an acceptance sent before expiry even if the match is confirmed after zero', () => {
    vi.useFakeTimers();
    try {
      const answer = new Subject<QuickPlayTicket>();
      const read = vi.fn().mockReturnValueOnce(of(state(offered))).mockReturnValue(new Subject<QuickPlayState>());
      const page = open(offered, vi.fn(), vi.fn(() => answer), read);
      vi.advanceTimersByTime(19_999);
      page.click('Accept game');
      vi.advanceTimersByTime(1000);
      page.fixture.detectChanges();
      expect(page.root.querySelector('time')?.textContent).toBe('Expires in 0:00');
      answer.next(matched);
      answer.complete();
      page.fixture.detectChanges();
      expect(page.navigate).toHaveBeenCalledExactlyOnceWith(['/games', 'matched-game']);
    } finally {
      vi.useRealTimers();
    }
  });

  it('accepts the displayed offer and waits for the second confirmation', () => {
    const respond = vi.fn().mockReturnValue(of({ ...offered, offer: { ...offered.offer!, yourResponse: 'Accepted' } }));
    const page = open(offered, vi.fn(), respond);
    expect(page.root.textContent).toContain('Game found · Unrated 5+0');
    page.click('Accept game');
    expect(respond).toHaveBeenCalledExactlyOnceWith('ready-check', 'accept');
    expect(page.root.textContent).toContain('Waiting for opponent');
    expect(page.root.textContent).not.toContain('Decline and leave');
    expect(page.navigate).not.toHaveBeenCalled();
  });

  it('shows the resumed search and keeps a newer offer when the decline notice would expire', () => {
    vi.useFakeTimers();
    try {
      const declined: QuickPlayTicket = {
        ...offered, status: 'Waiting', offer: { ...offered.offer!, status: 'Declined' },
      };
      const next: QuickPlayTicket = { ...offered, offer: { ...offered.offer!, id: 'new-offer' } };
      const read = vi.fn().mockReturnValueOnce(of(state(offered))).mockReturnValue(of(state(next)));
      const respond = vi.fn().mockReturnValue(of(declined));
      const page = open(offered, vi.fn(), respond, read);
      page.click('Accept game');
      expect(page.root.textContent).toContain('Opponent declined · Returning to search');

      window.dispatchEvent(new Event('focus'));
      page.fixture.detectChanges();
      expect(page.root.textContent).toContain('Game found · Unrated 5+0');
      expect(page.root.textContent).not.toContain('Opponent declined');
      vi.advanceTimersByTime(2000);
      page.fixture.detectChanges();
      expect(page.root.textContent).toContain('Game found · Unrated 5+0');
      page.click('Accept game');
      expect(respond).toHaveBeenLastCalledWith('new-offer', 'accept');
    } finally {
      vi.useRealTimers();
    }
  });

  it('refreshes after a reconnect that occurs during a state read', () => {
    const firstRead = new Subject<QuickPlayState>();
    const read = vi.fn().mockReturnValueOnce(firstRead).mockReturnValue(of(state(offered)));
    const page = open(null, vi.fn(), vi.fn(), read);
    window.dispatchEvent(new Event('online'));
    page.fixture.detectChanges();
    expect(read).toHaveBeenCalledTimes(1);

    firstRead.next(state(null));
    firstRead.complete();
    page.fixture.detectChanges();
    expect(read).toHaveBeenCalledTimes(2);
    expect(page.root.textContent).toContain('Game found · Unrated 5+0');
  });

  it('recovers cooldown from a state read without a ticket and enables an explicit search at expiry', () => {
    vi.useFakeTimers();
    try {
      const serverTime = Date.UTC(2026, 0, 1);
      vi.setSystemTime(serverTime - 300_000);
      const until = new Date(serverTime + 2000).toISOString();
      const read = vi.fn(() => of(state(null, String(serverTime), until)));
      const join = vi.fn().mockReturnValue(of(matched));
      const page = open(null, join, vi.fn(), read);
      const button = () => page.root.querySelector<HTMLButtonElement>('button')!;

      expect(page.root.querySelector('time')?.textContent).toBe('Search available in 0:02');
      expect(button().disabled).toBe(true);
      vi.advanceTimersByTime(1999);
      page.fixture.detectChanges();
      expect(button().disabled).toBe(true);
      vi.advanceTimersByTime(1);
      page.fixture.detectChanges();
      expect(button().disabled).toBe(false);
      expect(page.root.querySelector('time')).toBeNull();
      expect(join).not.toHaveBeenCalled();
      page.click('Find game · 5+0');
      expect(join).toHaveBeenCalledTimes(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('clears a blocked attempt and creates a fresh request after cooldown', () => {
    vi.useFakeTimers();
    try {
      const serverTime = Date.UTC(2026, 0, 1);
      const join = vi.fn().mockReturnValueOnce(throwError(() => ({
        status: 429,
        headers: new HttpHeaders({ 'X-Quick-Play-Server-Time': String(serverTime) }),
        error: { code: 'QuickPlayCooldown', cooldownUntil: new Date(serverTime + 1000).toISOString() },
      }))).mockReturnValueOnce(of(matched));
      const page = open(null, join);
      page.click('Find game · 5+0');
      expect(page.root.querySelector<HTMLButtonElement>('button')?.disabled).toBe(true);
      expect(page.root.querySelector('time')?.textContent).toBe('Search available in 0:01');
      vi.advanceTimersByTime(1000);
      page.fixture.detectChanges();
      expect(join).toHaveBeenCalledTimes(1);
      page.click('Find game · 5+0');
      expect(join.mock.calls[1][0].requestId).not.toBe(join.mock.calls[0][0].requestId);
    } finally {
      vi.useRealTimers();
    }
  });

  it('stops heartbeating a missing ticket even if the first recovery read fails', () => {
    vi.useFakeTimers();
    try {
      const read = vi.fn().mockReturnValueOnce(of(state(waiting)))
        .mockReturnValueOnce(throwError(() => ({ status: 0 }))).mockReturnValue(of(state(null)));
      const update = vi.fn().mockReturnValue(throwError(() => ({ status: 404 })));
      const page = open(waiting, vi.fn(), vi.fn(), read, update);
      vi.advanceTimersByTime(0);
      page.fixture.detectChanges();
      expect(page.root.textContent).toContain('Reconnecting');
      vi.advanceTimersByTime(2000);
      page.fixture.detectChanges();
      expect(page.root.textContent).toContain('Find game · 5+0');
      vi.advanceTimersByTime(20000);
      expect(update).toHaveBeenCalledExactlyOnceWith(waiting.id, 'heartbeat');
      expect(read).toHaveBeenCalledTimes(3);
    } finally {
      vi.useRealTimers();
    }
  });

  it('retires a lost join after reading its ticket and starts a new search after cancellation', () => {
    const join = vi.fn().mockReturnValue(throwError(() => ({ status: 0 })));
    const update = vi.fn();
    const read = vi.fn().mockReturnValue(of(state(null)));
    const page = open(null, join, vi.fn(), read, update);
    page.click('Find game · 5+0');
    const { requestId } = join.mock.calls[0][0];
    window.dispatchEvent(new Event('focus'));
    page.fixture.detectChanges();
    expect(page.root.textContent).toContain('Retry search');

    read.mockReturnValue(of(state({ ...waiting, id: requestId })));
    window.dispatchEvent(new Event('focus'));
    page.fixture.detectChanges();
    update.mockReturnValue(of({ ...waiting, id: requestId, status: 'Cancelled' }));
    page.click('Cancel search');
    expect(page.root.textContent).not.toContain('Retry search');
    page.click('Find game · 5+0');
    expect(join.mock.calls[1][0].previousTicketId).toBe(requestId);
    expect(join.mock.calls[1][0].requestId).not.toBe(requestId);
  });

  it('observes reservations away from My games without renewing the ticket', async () => {
    const router = TestBed.inject(Router);
    await router.navigateByUrl('/home');
    vi.useFakeTimers();
    try {
      const read = vi.fn().mockReturnValueOnce(of(state(waiting))).mockReturnValue(of(state(offered)));
      const update = vi.fn();
      const page = open(waiting, vi.fn(), vi.fn(), read, update);
      expect(page.root.textContent).toContain('Looking for an opponent');
      vi.advanceTimersByTime(2000);
      page.fixture.detectChanges();
      expect(page.root.textContent).toContain('Accept match');
      expect(page.root.querySelector('time')?.getAttribute('datetime')).toBe(offered.offer!.deadline);
      expect(update).not.toHaveBeenCalled();
      read.mockReturnValue(of(state(matched)));
      vi.advanceTimersByTime(2000);
      page.fixture.detectChanges();
      expect(page.navigate).not.toHaveBeenCalled();
      expect(page.root.querySelector('section')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('clears the search indicator on another page when the ticket is cancelled elsewhere', async () => {
    await TestBed.inject(Router).navigateByUrl('/home');
    const read = vi.fn().mockReturnValueOnce(of(state(waiting)))
      .mockReturnValue(of(state({ ...waiting, status: 'Cancelled' })));
    const page = open(waiting, vi.fn(), vi.fn(), read);
    expect(page.root.textContent).toContain('Looking for an opponent');
    window.dispatchEvent(new Event('focus'));
    page.fixture.detectChanges();
    expect(page.root.querySelector('section')).toBeNull();
    expect(page.navigate).not.toHaveBeenCalled();
  });
});

import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { GamesApi } from './games-api';
import { QuickPlay } from './quick-play';
import { QuickPlayTicket } from './quick-play.models';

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

  function open(current: QuickPlayTicket | null, join = vi.fn(), respond = vi.fn(), read = vi.fn(() => of(current))) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: GamesApi,
          useValue: {
            currentQuickPlayTicket: read,
            joinQuickPlay: join,
            respondToQuickPlay: respond,
          },
        },
      ],
    });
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
    expect(page.navigate).toHaveBeenCalledExactlyOnceWith(['/games', 'matched-game']);
  });

  it('offers the last match on reopen and uses its ticket as the next search baseline', () => {
    const join = vi.fn().mockReturnValue(throwError(() => ({ status: 0 })));
    const page = open(matched, join);
    expect(page.navigate).not.toHaveBeenCalled();
    expect(page.root.querySelector('a')?.getAttribute('href')).toBe('/games/matched-game');
    page.click('Find game · 5+0');
    expect(join.mock.calls[0][0].previousTicketId).toBe('old-ticket');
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
      const read = vi.fn().mockReturnValueOnce(of(offered)).mockReturnValue(of(next));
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
    const firstRead = new Subject<QuickPlayTicket | null>();
    const read = vi.fn().mockReturnValueOnce(firstRead).mockReturnValue(of(offered));
    const page = open(null, vi.fn(), vi.fn(), read);
    window.dispatchEvent(new Event('online'));
    page.fixture.detectChanges();
    expect(read).toHaveBeenCalledTimes(1);

    firstRead.next(null);
    firstRead.complete();
    page.fixture.detectChanges();
    expect(read).toHaveBeenCalledTimes(2);
    expect(page.root.textContent).toContain('Game found · Unrated 5+0');
  });
});

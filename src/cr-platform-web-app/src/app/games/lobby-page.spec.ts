import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { PrivateLobby } from './game.models';
import { GamesApi } from './games-api';
import { guestGames } from './guest-games';
import { LobbyPage } from './lobby-page';

describe('LobbyPage', () => {
  const open: PrivateLobby = {
    id: '1ae1fd73-7d50-43e2-bc5c-f9ef232fcdad', status: 'Open', revision: 0, isOwner: false,
    serverTime: '2026-01-01T00:00:00Z', expiresAt: '2026-01-01T00:00:02Z',
    hostName: 'Rook', guestName: null, gameId: null, timeControl: null,
  };

  afterEach(() => vi.useRealTimers());

  function render(lobby: ReturnType<typeof vi.fn>, guest = false, updateLobby = vi.fn()) {
    vi.useFakeTimers();
    vi.setSystemTime(Date.parse(open.serverTime) - 20 * 60_000);
    TestBed.configureTestingModule({ providers: [
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ lobbyId: open.id }) } } },
      { provide: guestGames, useValue: guest },
    ] }).overrideComponent(LobbyPage, { set: { providers: [{ provide: GamesApi, useValue: { lobby, updateLobby } }] } });
    const fixture = TestBed.createComponent(LobbyPage);
    const root: HTMLElement = fixture.nativeElement;
    fixture.detectChanges();
    vi.advanceTimersByTime(0);
    fixture.detectChanges();
    return { fixture, root };
  }

  it('shows the badge only beside the returning guest when their name matches the host', () => {
    const { root } = render(vi.fn().mockReturnValue(of({ ...open, guestName: open.hostName })), true);
    const badge = root.querySelector('.guest-badge');

    expect(root.textContent).toContain('Invitation from Rook');
    expect(root.querySelectorAll('.guest-badge')).toHaveLength(1);
    expect(badge?.textContent).toBe('Guest');
    expect(badge?.parentElement?.textContent?.trim()).toMatch(/^Playing as Rook\s+Guest$/);
  });

  it('disables joining at the server deadline and stops reads after expiry is confirmed', () => {
    const expiry = new Subject<PrivateLobby>();
    const lobby = vi.fn().mockReturnValueOnce(of(open)).mockReturnValueOnce(expiry);
    const { fixture, root } = render(lobby);

    expect(root.querySelector('time')?.textContent).toBe('Expires in 0:02');
    expect(root.querySelector('button')?.disabled).toBe(false);
    vi.advanceTimersByTime(2000);
    fixture.detectChanges();
    expect(lobby).toHaveBeenCalledTimes(2);
    expect(root.querySelector('button')?.disabled).toBe(true);

    expiry.next({ ...open, status: 'Expired', revision: 1, serverTime: open.expiresAt });
    expiry.complete();
    fixture.detectChanges();
    expect(root.textContent).toContain('Invitation expired');
    vi.advanceTimersByTime(6000);
    expect(lobby).toHaveBeenCalledTimes(2);
  });

  it('tells visitors how to replace an unavailable link and removes the join action', () => {
    const lobby = vi.fn().mockReturnValueOnce(of(open))
      .mockReturnValue(throwError(() => ({ status: 404, error: { code: 'NotFound' } })));
    const { fixture, root } = render(lobby, true);
    expect(root.querySelector('form')).not.toBeNull();

    vi.advanceTimersByTime(2000);
    fixture.detectChanges();
    expect(root.querySelector('[role="alert"]')?.textContent)
      .toContain('This invitation is unavailable. Ask the host for a new link.');
    expect(root.querySelector('form')).toBeNull();
    vi.advanceTimersByTime(6000);
    expect(lobby).toHaveBeenCalledTimes(2);
  });

  it('keeps a link unavailable when a pending preview arrives after a lost join race', () => {
    const invitation = { ...open, expiresAt: '2026-01-01T00:02:00Z' };
    const pending = new Subject<PrivateLobby>();
    const lobby = vi.fn().mockReturnValueOnce(of(invitation)).mockReturnValue(pending);
    const updateLobby = vi.fn().mockReturnValue(throwError(() => ({ status: 404, error: { code: 'NotFound' } })));
    const { fixture, root } = render(lobby, false, updateLobby);
    vi.advanceTimersByTime(3000);

    root.querySelector('button')!.click();
    pending.next(invitation);
    pending.complete();
    fixture.detectChanges();
    expect(updateLobby).toHaveBeenCalledExactlyOnceWith(invitation, 'join');
    expect(root.querySelector('[role="alert"]')?.textContent)
      .toContain('This invitation is unavailable. Ask the host for a new link.');
    expect(root.querySelector('button')).toBeNull();
    vi.advanceTimersByTime(3000);
    expect(lobby).toHaveBeenCalledTimes(2);
  });
});

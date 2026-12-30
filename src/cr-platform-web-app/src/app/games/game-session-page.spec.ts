import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { AuthSession } from '../identity/auth-session';
import { authGuard } from '../identity/auth.guard';
import { LoginPage } from '../identity/login-page';
import { RefreshJournal } from '../identity/refresh-journal';
import { SessionRecoveryPage } from '../identity/session-recovery-page';
import { createTestRefreshJournal } from '../identity/testing-refresh-journal';
import { installTestWebLocks } from '../identity/testing-web-locks';
import { ChessBoard } from './chess-board/chess-board';
import { boardBytes, boardSnapshotMessage, boardUpdateMessage } from './game-board-test-fixtures';
import { GameLiveUpdates } from './game-live-updates';
import { GameSessionPage } from './game-session-page';
import { GameBoard, gameIdPattern, GameListItem } from './game.models';
import { MoveKind } from './protobuf/live_game_board_v1_pb';

const id = '1ae1fd73-7d50-43e2-bc5c-f9ef232fcdad';
const position: GameBoard = {
  game: { id, whitePlayerId: 'white', blackPlayerId: 'black', status: 'Active', revision: 1,
    whiteGuestName: null, blackGuestName: null,
    fen: '7k/P7/8/8/8/8/8/7K w - - 0 1', sideToMove: 'White', winner: null, endReason: null, drawOfferedBy: null,
    invitationExpiresAt: null, rematchExpiresAt: null, rematchOfferedBy: null, rematchGameId: null, clock: null,
    serverTime: '2026-01-01T00:00:00Z' },
  moves: [], moveNotation: [], legalMoves: ['a7a8q'], drawClaims: [],
  whitePlayer: { displayName: 'WhiteKnight', isGuest: false },
  blackPlayer: { displayName: 'BlackKnight', isGuest: false },
};

function renderedPosition(harness: RouterTestingHarness) {
  const board = harness.routeDebugElement!.query(By.directive(ChessBoard)).componentInstance as ChessBoard;
  return board.position();
}

describe('games across browser logins', () => {
  afterEach(() => sessionStorage.clear());

  function setup() {
    const loginKey = signal<string | null>('white');
    const state = signal('authenticated');
    const updates = new Subject<number | null>();
    const listUpdates = new Subject<null>();
    TestBed.configureTestingModule({ providers: [
      provideHttpClient(), provideHttpClientTesting(),
      provideRouter([{ path: 'games', component: GameSessionPage }, { path: 'games/:id', component: GameSessionPage }]),
      { provide: AuthSession, useValue: { loginKey, state, getAccessToken: async (key: string) => key === loginKey() ? key : null } },
      { provide: GameLiveUpdates, useValue: { watch: () => updates, watchMyGames: () => listUpdates } },
    ] });
    const http = TestBed.inject(HttpTestingController);
    const request = (url: string) => vi.waitFor(() => http.expectOne(url));
    return { loginKey, state, http, request, updates, listUpdates };
  }

  it('keeps the selection during refresh and reads a full board for a new player at the same revision', async () => {
    const { loginKey, state, http, request, updates } = setup();
    const boardUrl = `/api/games/${id}/board`;
    const harness = await RouterTestingHarness.create('/games/' + id);
    (await request('/api/identity/me')).flush({ userId: 'white' });
    const initialBoard = await request(boardUrl);
    expect(initialBoard.request.headers.get('Accept')).toBe('application/protobuf');
    initialBoard.flush(boardBytes(boardSnapshotMessage({ ...position, legalMoves: ['a7a8q', 'a7a8n'] })));
    harness.detectChanges();
    const whitePosition = renderedPosition(harness);
    const page = harness.routeNativeElement!;
    const pawn = page.querySelector<HTMLButtonElement>('[data-square="a7"]')!;
    pawn.click();
    page.querySelector<HTMLButtonElement>('[data-square="a8"]')!.click();
    const promotion = () => page.querySelector('[aria-label="Choose promotion piece"]');
    state.set('checking');
    harness.detectChanges();
    expect(pawn.getAttribute('aria-pressed')).toBe('true');
    expect(promotion()).not.toBeNull();
    state.set('authenticated');
    updates.next(2);
    const lateBoard = await request(boardUrl + '?afterRevision=1&afterPly=0');

    loginKey.set('black');
    harness.detectChanges();
    expect(updates.observed).toBe(false);
    expect(lateBoard.cancelled).toBe(true);
    expect(page.querySelector('.board')).toBeNull();
    const nextBoard = await request(boardUrl);
    expect(nextBoard.request.headers.get('Authorization')).toBe('Bearer black');
    nextBoard.flush(boardBytes(boardSnapshotMessage({ ...position, legalMoves: [] })));
    (await request('/api/identity/me')).flush({ userId: 'black' });
    harness.detectChanges();
    expect(page.textContent).toContain('You play Black');
    expect(renderedPosition(harness)).not.toBe(whitePosition);
    expect(page.querySelector('[data-square][aria-pressed="true"]')).toBeNull();
    expect(promotion()).toBeNull();

    loginKey.set('outsider');
    harness.detectChanges();
    (await request('/api/identity/me')).flush({ userId: 'outsider' });
    (await request(boardUrl)).flush(null, { status: 404, statusText: 'Not found' });
    harness.detectChanges();
    expect(page.textContent).toContain('This game is unavailable');
    expect(page.querySelector('.board')).toBeNull();
    http.verify();
  });

  it('discards the old list, pagination and pending creation when the login changes', async () => {
    const { loginKey, http, request, listUpdates } = setup();
    const harness = await RouterTestingHarness.create('/games');
    const lateIdentity = await request('/api/identity/me');
    const listUrl = '/api/games?status=Pending';
    const oldRow: GameListItem = {
      id, opponentId: 'old-opponent', opponentName: 'OldOpponent', opponentIsGuest: false,
      color: 'White', status: 'Pending', createdAt: null, invitationExpiresAt: null,
      isYourTurn: false, winner: null, endReason: null, isLobby: false, timeControl: null,
    };
    (await request(listUrl)).flush({ items: [oldRow], nextCursor: id, serverTime: position.game.serverTime });
    harness.detectChanges();
    const page = harness.routeNativeElement!;
    const loadMore = () => [...page.querySelectorAll('button')].find(button => button.textContent?.trim() === 'Load more');
    expect(page.textContent).toContain('OldOpponent');
    loadMore()!.click();
    const lateList = await request(`${listUrl}&before=${id}`);
    listUpdates.next(null);
    const input = page.querySelector<HTMLInputElement>('#opponent-username')!;
    input.value = 'BlackKnight';
    input.dispatchEvent(new Event('input'));
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    const lateCreation = await request('/api/games');
    expect(lateCreation.request.body.opponentUsername).toBe('BlackKnight');
    expect(lateCreation.request.body.opponentId).toBeUndefined();
    expect(lateCreation.request.body.requestId).toMatch(gameIdPattern);
    loginKey.set('black');
    // The response can arrive before Angular has destroyed the previous view.
    lateCreation.flush(position.game);
    listUpdates.next(null);
    harness.detectChanges();
    expect(lateList.cancelled).toBe(true);
    expect(lateIdentity.cancelled).toBe(true);
    (await request('/api/identity/me')).flush({ userId: 'black', username: 'BlackKnight' });
    const newList = await request(listUrl);
    expect(newList.request.headers.get('Authorization')).toBe('Bearer black');
    newList.flush({ items: [], nextCursor: null, serverTime: position.game.serverTime });
    harness.detectChanges();
    expect(page.querySelector<HTMLInputElement>('#opponent-username')!.value).toBe('');
    expect(page.textContent).not.toContain('OldOpponent');
    expect(loadMore()).toBeUndefined();
    expect(page.textContent).not.toContain('Retry creation');
    expect(page.querySelector<HTMLInputElement>('#your-username')!.value).toBe('BlackKnight');
    http.verify();
  });
});

describe('session recovery on an open game board', () => {
  const gameUrl = `/games/${id}`;
  const boardUrl = `/api${gameUrl}/board`;
  const moveUrl = `/api${gameUrl}/moves`;
  const refreshUrl = '/api/identity/web/refresh';
  const loginUrl = `/login?gameId=${id}`;
  const recoveryUrl = `/session-unavailable?gameId=${id}`;
  const sessionResponse = { code: 'Success', tokenType: 'Bearer', accessToken: 'game-access', expiresIn: 600 };
  const moved: GameBoard = {
    ...position,
    game: { ...position.game, fen: 'Q6k/8/8/8/8/8/8/7K b - - 0 1', revision: 2, sideToMove: 'Black' },
    moves: ['a7a8q'], moveNotation: [{ san: 'a8=Q+', moveNumber: '1', color: 'White' }], legalMoves: [],
  };
  let http: HttpTestingController;
  let router: Router;
  let harness: RouterTestingHarness;
  let updates: Subject<number | null>;
  let restoreLocks: () => void;

  beforeEach(async () => {
    localStorage.clear();
    restoreLocks = installTestWebLocks();
    updates = new Subject<number | null>();
    TestBed.configureTestingModule({ providers: [
      provideHttpClient(), provideHttpClientTesting(),
      provideRouter([
        { path: 'games/:id', canActivate: [authGuard], component: GameSessionPage },
        { path: 'session-unavailable', component: SessionRecoveryPage },
        { path: 'login', component: LoginPage },
      ]),
      { provide: RefreshJournal, useValue: createTestRefreshJournal() },
      { provide: GameLiveUpdates, useValue: { watch: () => updates } },
    ] });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    harness = await RouterTestingHarness.create();
    const navigation = harness.navigateByUrl(gameUrl, GameSessionPage);
    (await request(refreshUrl)).flush(sessionResponse);
    await navigation;
    await showBoard(position);
  });

  afterEach(() => {
    restoreLocks();
    vi.restoreAllMocks();
    localStorage.clear();
    http.verify();
  });

  function request(url: string) {
    return vi.waitFor(() => http.expectOne(url));
  }

  async function showBoard(board: GameBoard): Promise<void> {
    (await request('/api/identity/me')).flush({ userId: 'white' });
    (await request(boardUrl)).flush(boardBytes(boardSnapshotMessage(board)));
    harness.detectChanges();
  }

  function page(): HTMLElement {
    return harness.routeNativeElement!;
  }

  function expireAccessToken(): void {
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 601000);
  }

  it('reads the latest board when the connection returns without replaying a move', async () => {
    page().querySelector<HTMLButtonElement>('[data-square="a7"]')!.click();
    page().querySelector<HTMLButtonElement>('[data-square="a8"]')!.click();
    const move = await request(moveUrl);
    expect(move.request.method).toBe('POST');
    expect(move.request.body).toEqual({ expectedRevision: 1, move: 'a7a8q' });
    move.error(new ProgressEvent('error'));
    const currentBoardUrl = boardUrl + '?afterRevision=1&afterPly=0';
    (await request(currentBoardUrl)).error(new ProgressEvent('error'));
    harness.detectChanges();

    expect(page().textContent).toContain('Connection interrupted');
    expect(page().querySelector('.board')).not.toBeNull();
    expect(page().querySelector('a[href^="/login"]')).toBeNull();

    window.dispatchEvent(new Event('online'));
    (await request(currentBoardUrl)).flush(boardBytes(boardUpdateMessage(moved, 0, [
      { move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD },
    ])));
    harness.detectChanges();
    expect(page().textContent).not.toContain('Connection interrupted');
    expect(page().textContent).toContain('1. a8=Q+');
    http.expectNone(moveUrl);
    http.expectNone(refreshUrl);
  });

  it('catches up from both cursors after reconnect and keeps the board on a 204', async () => {
    const model = renderedPosition(harness);
    const importFen = vi.spyOn(model, 'importFen');
    const makeMove = vi.spyOn(model, 'makeMove');
    const reply = { ...position, game: { ...position.game, revision: 3 } };
    updates.next(null);
    const incremental = await request(boardUrl + '?afterRevision=1&afterPly=0');
    incremental.flush(boardBytes(boardUpdateMessage(reply, 0, [
      { move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD },
      { move: 'h8g7', san: 'Kg7', kind: MoveKind.STANDARD },
    ])));
    harness.detectChanges();
    expect(renderedPosition(harness)).toBe(model);
    expect(page().querySelector('[data-square="a8"]')?.getAttribute('aria-label')).toBe('a8, White queen');
    expect(page().querySelector('[data-square="g7"]')?.getAttribute('aria-label')).toBe('g7, Black king');

    const cells = model.cells();
    updates.next(null);
    (await request(boardUrl + '?afterRevision=3&afterPly=2')).flush(null, { status: 204, statusText: 'No Content' });
    harness.detectChanges();
    expect(renderedPosition(harness)).toBe(model);
    expect(model.cells()).toBe(cells);
    expect(importFen).not.toHaveBeenCalled();
    expect(makeMove.mock.calls).toEqual([['a7', 'a8'], ['h8', 'g7']]);
  });

  it.each([
    ['a mismatched base ply', boardUpdateMessage(moved, 1, [
      { move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD },
    ])],
    ['an invalid second move', boardUpdateMessage({ ...position, game: { ...position.game, revision: 3 } }, 0, [
      { move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD },
      { move: 'h7g6', san: 'Kg6', kind: MoveKind.STANDARD },
    ])],
  ] as const)('keeps the old position until a snapshot replaces %s', async (_, response) => {
    const model = renderedPosition(harness);
    const cells = model.cells();
    const importFen = vi.spyOn(model, 'importFen');
    updates.next(2);
    const incremental = await request(boardUrl + '?afterRevision=1&afterPly=0');
    incremental.flush(boardBytes(response));

    const snapshot = await request(boardUrl);
    harness.detectChanges();
    expect(model.cells()).toBe(cells);
    expect(importFen).not.toHaveBeenCalled();
    expect(page().querySelector('[data-square="a7"]')?.getAttribute('aria-label')).toBe('a7, White pawn');
    expect(page().querySelectorAll('.move-list li')).toHaveLength(0);
    snapshot.flush(boardBytes(boardSnapshotMessage(moved)));
    harness.detectChanges();

    expect(renderedPosition(harness)).toBe(model);
    expect(importFen).toHaveBeenCalledExactlyOnceWith(moved.game.fen);
    expect(page().querySelector('[data-square="a8"]')?.getAttribute('aria-label')).toBe('a8, White queen');
    expect([...page().querySelectorAll('.move-list li')].map(move => move.textContent?.trim())).toEqual(['1. a8=Q+']);
    updates.next(2);
    http.expectNone(boardUrl + '?afterRevision=2&afterPly=1');
  });

  it('returns from session recovery to the same game after the access token expired offline', async () => {
    const online = vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    expireAccessToken();
    updates.next(null);
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(page().querySelector(`a[href="${recoveryUrl}"]`)).not.toBeNull();
    });
    expect(page().querySelector('.board')).not.toBeNull();
    const resign = [...page().querySelectorAll('button')].find(button => button.textContent === 'Resign');
    expect(resign?.disabled).toBe(true);
    expect(page().querySelector('a[href^="/login"]')).toBeNull();
    http.expectNone(refreshUrl);

    const recovery = await harness.navigateByUrl(recoveryUrl, SessionRecoveryPage);
    online.mockReturnValue(true);
    const retry = recovery.retry();
    (await request(refreshUrl)).flush(sessionResponse);
    await retry;
    expect(router.url).toBe(gameUrl);
    await showBoard(moved);
    expect(page().textContent).toContain('1. a8=Q+');
  });

  it('requires a new sign-in after a lost refresh response and reopens the same game', async () => {
    expireAccessToken();
    updates.next(null);
    (await request(refreshUrl)).error(new ProgressEvent('error'));
    await vi.waitFor(() => {
      harness.detectChanges();
      expect(page().textContent).toContain('Sign in again to continue');
    });
    expect(page().querySelector('.board')).toBeNull();
    expect(page().querySelector(`a[href="${loginUrl}"]`)).not.toBeNull();
    expect(page().querySelector('a[href^="/session-unavailable"]')).toBeNull();
    http.expectNone(refreshUrl);

    const login = await harness.navigateByUrl(loginUrl, LoginPage);
    login.form.setValue({ email: 'player@example.test', password: 'Synthetic-password9!' });
    const signIn = login.submit();
    (await request('/api/identity/web/login')).flush(sessionResponse);
    await signIn;
    await vi.waitFor(() => expect(router.url).toBe(gameUrl));
    await showBoard(moved);
    expect(page().textContent).toContain('1. a8=Q+');
    http.expectNone(refreshUrl);
  });
});

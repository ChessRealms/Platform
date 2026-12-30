import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { BehaviorSubject, map, NEVER, Observable, of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { AuthSession } from '../identity/auth-session';
import { ChessBoard } from './chess-board/chess-board';
import { GameBoardSync } from './game-board-sync';
import { boardSnapshotMessage, boardUpdateMessage } from './game-board-test-fixtures';
import { GamePage } from './game-page';
import { GameLiveUpdates } from './game-live-updates';
import { Game, GameBoard } from './game.models';
import { GamesApi } from './games-api';
import { BoardResponse, MoveKind } from './protobuf/live_game_board_v1_pb';
import { QuickPlayTicket } from './quick-play.models';

describe('GamePage', () => {
  const id = '1ae1fd73-7d50-43e2-bc5c-f9ef232fcdad';
  const game: Game = {
    id, whitePlayerId: 'white', blackPlayerId: 'black', status: 'Active', revision: 22,
    whiteGuestName: null, blackGuestName: null,
    fen: '7k/P7/8/8/8/8/8/7K w - - 0 12', sideToMove: 'White', winner: null, endReason: null, drawOfferedBy: null,
    invitationExpiresAt: null,
    rematchExpiresAt: null, rematchOfferedBy: null, rematchGameId: null,
    clock: null,
    serverTime: '2026-01-01T00:00:00Z',
  };
  const initial: GameBoard = {
    game, moves: [], moveNotation: [], legalMoves: ['a7a8q', 'a7a8r', 'a7a8b', 'a7a8n'], drawClaims: [],
    whitePlayer: { displayName: 'WhiteKnight', isGuest: false },
    blackPlayer: { displayName: 'BlackKnight', isGuest: false },
  };

  afterEach(() => {
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  function open(board: (...args: Parameters<GamesApi['board']>) => Observable<GameBoard | BoardResponse | null>,
    move = vi.fn().mockReturnValue(of(game)),
    updates: Observable<number | null> = NEVER, params = of(convertToParamMap({ id })), updateInvitation = vi.fn(),
    finish = vi.fn(), participation?: { playerId?: string; ticket?: QuickPlayTicket }) {
    const watch = vi.fn(() => updates);
    const currentQuickPlayTicket = vi.fn(() => of(participation?.ticket ?? null));
    const readBoard = (...args: Parameters<GamesApi['board']>) =>
      board(...args).pipe(
        map(result => result && 'game' in result ? boardSnapshotMessage(result) : result),
      );
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: AuthSession, useValue: { state: () => 'authenticated' } },
        { provide: GameLiveUpdates, useValue: { watch } },
        { provide: ActivatedRoute, useValue: { paramMap: params } },
      ],
    }).overrideComponent(GamePage, { set: { providers: [
      GameBoardSync,
      { provide: GamesApi, useValue: {
        me: () => of({ userId: participation?.playerId ?? 'white' }), board: readBoard, move, updateInvitation, finish,
        currentQuickPlayTicket,
      } },
    ] } });
    const fixture = TestBed.createComponent(GamePage);
    return { fixture, page: fixture.componentInstance, sync: fixture.debugElement.injector.get(GameBoardSync), watch, currentQuickPlayTicket };
  }

  it('uses server legal moves and requires an explicit promotion choice', () => {
    const move = vi.fn().mockReturnValue(of(game));
    const { page } = open(vi.fn().mockReturnValue(of(initial)), move);
    page.select('a7');
    expect([...page.targets()]).toEqual(['a8']);
    page.select('a8');
    expect(page.promotion()).toEqual(initial.legalMoves);
    expect(move).not.toHaveBeenCalled();
    page.play('a7a8n');
    expect(move).toHaveBeenCalledWith(expect.objectContaining({ id, revision: game.revision }), 'a7a8n');
  });

  it('animates and sounds our confirmed promotion and the opposing capture once each', () => {
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue(undefined);
    const updates = new Subject<number | null>();
    const submitted = new Subject<Game>();
    const promoted = { ...initial, game: {
      ...game, revision: 23, sideToMove: 'Black' as const, fen: 'Q7/1k6/8/8/8/8/8/7K b - - 0 12',
    } };
    const promotion = boardUpdateMessage(promoted, 0, [{ move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD }]);
    const reply = boardUpdateMessage({ ...initial, game: { ...game, revision: 24 } }, 1,
      [{ move: 'b7a8', san: 'Kxa8', kind: MoveKind.STANDARD }]);
    const board = vi.fn()
      .mockReturnValueOnce(of({ ...initial, game: { ...game, fen: '8/Pk6/8/8/8/8/8/7K w - - 0 12' } }))
      .mockReturnValueOnce(of(promotion))
      .mockReturnValueOnce(of(promotion))
      .mockReturnValueOnce(of(reply));
    const { fixture, page, sync } = open(board, vi.fn(() => submitted), updates);
    fixture.detectChanges();
    const rendered = fixture.debugElement.query(By.directive(ChessBoard)).componentInstance as ChessBoard;
    const position = sync.board()!.position;
    expect(rendered.position()).toBe(position);
    const importFen = vi.spyOn(position, 'importFen');
    const makeMove = vi.spyOn(position, 'makeMove');
    page.select('a7');
    page.select('a8');
    page.play('a7a8q');
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const moving = () => root.querySelector<HTMLElement>('.moving-piece');
    expect(moving()).toBeNull();
    expect(play).not.toHaveBeenCalled();
    expect(makeMove).not.toHaveBeenCalled();

    submitted.next(promoted.game);
    expect(position.getPiece('a7')).toBe('P');
    submitted.complete();
    fixture.detectChanges();
    const pawn = moving()!;
    expect(pawn.querySelector('img')?.getAttribute('src')).toBe('chess-pieces/wp.svg');
    expect(root.querySelector('[data-square="a8"]')?.getAttribute('aria-label')).toBe('a8, White queen');
    expect(position.getPiece('a8')).toBe('Q');
    expect(play).toHaveBeenCalledTimes(1);
    updates.next(23);
    sync.retry();
    fixture.detectChanges();
    expect(moving()).toBe(pawn);
    expect(play).toHaveBeenCalledTimes(1);
    updates.next(24);
    fixture.detectChanges();
    expect(pawn.isConnected).toBe(false);
    expect(root.querySelectorAll('.moving-piece')).toHaveLength(1);
    expect(moving()?.querySelector('img')?.getAttribute('src')).toBe('chess-pieces/bk.svg');
    moving()!.dispatchEvent(new Event('animationend'));
    fixture.detectChanges();
    expect(root.querySelector('.moving-piece, .arriving')).toBeNull();
    expect(rendered.position()).toBe(position);
    expect(sync.board()?.position).toBe(position);
    expect(makeMove.mock.calls).toEqual([['a7', 'a8'], ['b7', 'a8']]);
    expect(importFen).not.toHaveBeenCalled();
    expect(position.getPiece('a8')).toBe('k');
    expect(sync.board()?.moves).toEqual(['a7a8q', 'b7a8']);
    expect(play).toHaveBeenCalledTimes(2);
  });

  it('moves the king and rook together and interrupts both for a quick reply', () => {
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue(undefined);
    const updates = new Subject<number | null>();
    const start = {
      ...initial, game: { ...game, fen: 'r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1' }, legalMoves: ['e1g1'],
    };
    const board = vi.fn().mockReturnValueOnce(of(start))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: { ...game, revision: 23, sideToMove: 'Black' } },
        0, [{ move: 'e1g1', san: 'O-O', kind: MoveKind.CASTLING }])))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: { ...game, revision: 24 } },
        1, [{ move: 'e8c8', san: 'O-O-O', kind: MoveKind.CASTLING }])));
    const { fixture } = open(board, undefined, updates);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const moving = () => [...root.querySelectorAll<HTMLElement>('.moving-piece')];
    const images = () => moving().map(el => el.querySelector('img')?.getAttribute('src'));
    const offsets = () => moving().map(el => el.style.getPropertyValue('--offset'));
    updates.next(23);
    fixture.detectChanges();
    const first = moving();
    expect(images()).toEqual(['chess-pieces/wk.svg', 'chess-pieces/wr.svg']);
    expect(offsets()).toEqual(['translate(-200%, 0%)', 'translate(200%, 0%)']);
    expect(play).toHaveBeenCalledOnce();

    updates.next(24);
    fixture.detectChanges();
    expect(first.every(el => !el.isConnected)).toBe(true);
    expect(images()).toEqual(['chess-pieces/bk.svg', 'chess-pieces/br.svg']);
    expect(offsets()).toEqual(['translate(200%, 0%)', 'translate(-300%, 0%)']);
    moving()[0].dispatchEvent(new Event('animationend'));
    fixture.detectChanges();
    expect(root.querySelector('.moving-piece, .arriving')).toBeNull();
    expect(play).toHaveBeenCalledTimes(2);
  });

  it('ignores a read superseded by a move command before it can change the shared position', () => {
    const updates = new Subject<number | null>();
    const delayed = new Subject<BoardResponse>();
    const submitted = new Subject<Game>();
    const promoted = { ...initial, game: { ...game, revision: 23, sideToMove: 'Black' as const } };
    const promotion = boardUpdateMessage(promoted, 0, [{ move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD }]);
    const board = vi.fn().mockReturnValueOnce(of(initial)).mockReturnValueOnce(delayed)
      .mockReturnValueOnce(of(promotion));
    const { sync, page } = open(board, vi.fn(() => submitted), updates);
    const before = sync.board()!;
    const cells = before.position.cells();
    updates.next(null);
    page.play('a7a8q');
    delayed.next(promotion);
    expect(sync.board()).toBe(before);
    expect(before.position.cells()).toBe(cells);
    expect(board).toHaveBeenCalledTimes(2);

    submitted.next(promoted.game);
    submitted.complete();
    expect(sync.board()?.moves).toEqual(['a7a8q']);
    expect(before.position.getPiece('a8')).toBe('Q');
  });

  it('skips both effects on catch-up, full snapshots, state-only updates and batched moves', () => {
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue(undefined);
    const updates = new Subject<number | null>();
    const moved = { ...initial, game: { ...game, revision: 23, sideToMove: 'Black' as const } };
    const board = vi.fn().mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(of(boardUpdateMessage(moved, 0, [{ move: 'a7a8q', san: 'a8=Q+', kind: MoveKind.STANDARD }])))
      .mockReturnValueOnce(of({ ...initial, game: { ...game, revision: 24, fen: 'Q7/6k1/8/8/8/8/8/7K w - - 0 13' },
        moves: ['a7a8q', 'h8g7'], moveNotation: [
          { san: 'a8=Q+', color: 'White', moveNumber: '12' }, { san: 'Kg7', color: 'Black', moveNumber: '12' },
        ] }))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: { ...game, revision: 25, drawOfferedBy: 'Black' } }, 2, [])))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: { ...game, revision: 27 } }, 2, [
        { move: 'a8a6', san: 'Qa6', kind: MoveKind.STANDARD }, { move: 'g7g6', san: 'Kg6', kind: MoveKind.STANDARD },
      ])));
    const { fixture, sync } = open(board, undefined, updates);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.moving-piece')).toBeNull();
    for (const revision of [null, 24, 25, 27]) {
      updates.next(revision);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.moving-piece')).toBeNull();
    }
    expect(sync.board()?.moves).toEqual(['a7a8q', 'h8g7', 'a8a6', 'g7g6']);
    expect(play).not.toHaveBeenCalled();
  });

  it('shows SAN by move number and color when Black moved first and highlights the last coordinate move', () => {
    const { fixture } = open(vi.fn().mockReturnValue(of({
      ...initial,
      game: { ...game, fen: '2kr3r/8/8/8/8/8/8/R4RK1 b - - 2 38', sideToMove: 'Black' },
      moves: ['e8c8', 'e1g1'],
      moveNotation: [
        { san: 'O-O-O', moveNumber: '37', color: 'Black' },
        { san: 'O-O', moveNumber: '38', color: 'White' },
      ],
      legalMoves: [],
    })));
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    const moves = [...page.querySelectorAll('.move-list li')];
    expect(moves.map(move => move.textContent?.trim())).toEqual(['37… O-O-O', '38. O-O']);
    expect(moves[0].classList.contains('black-move')).toBe(true);
    expect(moves[1].classList.contains('black-move')).toBe(false);
    expect([...page.querySelectorAll('.square.last-move')].map(square => square.getAttribute('data-square')))
      .toEqual(['e1', 'g1']);
  });

  it('keeps a selected piece when offering a draw and receiving a decline after reconnect', () => {
    const updates = new Subject<number | null>();
    const offered: Game = { ...game, revision: 23, drawOfferedBy: 'White' };
    const declined = { ...game, revision: 24 };
    const response = new Subject<Game>();
    const finish = vi.fn().mockReturnValue(response);
    const board = vi.fn().mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: offered }, 0, [])))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: declined }, 0, [])));
    const { page } = open(board, undefined, updates, undefined, undefined, finish);

    page.select('a7');
    page.finish({ kind: 'offer' });
    expect(finish).toHaveBeenCalledWith(expect.objectContaining({ id, revision: game.revision }), { kind: 'offer' });
    expect(page.selected()).toBe('a7');

    response.next(offered);
    response.complete();
    expect(page.game()?.drawOfferedBy).toBe('White');
    expect(page.selected()).toBe('a7');

    updates.next(null);
    expect(page.game()?.revision).toBe(24);
    expect(page.game()?.drawOfferedBy).toBeNull();
    expect(page.selected()).toBe('a7');
    expect([...page.targets()]).toEqual(['a8']);
  });

  it('keeps the promotion menu when receiving a draw offer and declining it', () => {
    const updates = new Subject<number | null>();
    const offered: Game = { ...game, revision: 23, drawOfferedBy: 'Black' };
    const declined = { ...game, revision: 24 };
    const move = vi.fn().mockReturnValue(of(game));
    const finish = vi.fn().mockReturnValue(of(declined));
    const board = vi.fn().mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(of(boardUpdateMessage({ ...initial, game: offered,
        legalMoves: [...initial.legalMoves].reverse() }, 0, [])))
      .mockReturnValue(of(boardUpdateMessage({ ...initial, game: declined }, 0, [])));
    const { fixture, page } = open(board, move, updates, undefined, undefined, finish);
    const menu = () => (fixture.nativeElement as HTMLElement).querySelector('[aria-label="Choose promotion piece"]');

    page.select('a7');
    page.select('a8');
    updates.next(null);
    fixture.detectChanges();
    expect(page.game()?.drawOfferedBy).toBe('Black');
    expect(menu()).not.toBeNull();
    expect(page.selected()).toBe('a7');

    page.finish({ kind: 'decline' });
    fixture.detectChanges();
    expect(finish).toHaveBeenCalledWith(expect.objectContaining({ id, revision: offered.revision }), { kind: 'decline' });
    expect(page.game()?.drawOfferedBy).toBeNull();
    expect(menu()).not.toBeNull();
    expect(page.promotion()).toEqual(initial.legalMoves);
    page.play('a7a8n');
    expect(move).toHaveBeenCalledWith(expect.objectContaining({ id, revision: declined.revision }), 'a7a8n');
  });

  it.each([
    ['the position changes', { ...initial, game: { ...game, fen: game.fen.replace('7k', '6k1') } }],
    ['the turn changes', { ...initial, game: { ...game, fen: game.fen.replace(' w ', ' b '), sideToMove: 'Black' } }],
    ['the legal moves change', { ...initial, legalMoves: initial.legalMoves.slice(0, 3) }],
    ['the game finishes', { ...initial, game: { ...game, status: 'Finished' } }],
  ] satisfies [string, GameBoard][])('clears both move inputs after reconnect when %s', (_, next) => {
    const updates = new Subject<number | null>();
    const board = vi.fn().mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(of({ ...next, game: { ...next.game, revision: 23 } }));
    const { page } = open(board, undefined, updates);

    page.select('a7');
    page.select('a8');
    updates.next(null);

    expect(page.selected()).toBeNull();
    expect(page.promotion()).toEqual([]);
  });

  it('clears both move inputs when switching to a game with the same position', () => {
    const nextId = '81e318fb-8db7-4262-ad80-780ce7e343fc';
    const params = new BehaviorSubject(convertToParamMap({ id }));
    const board = vi.fn().mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(of({ ...initial, game: { ...game, id: nextId } }));
    const { page, sync } = open(board, undefined, NEVER, params);
    const previous = sync.board()!.position;

    page.select('a7');
    page.select('a8');
    params.next(convertToParamMap({ id: nextId }));

    expect(sync.board()!.position).not.toBe(previous);
    expect(page.selected()).toBeNull();
    expect(page.promotion()).toEqual([]);
  });

  it('labels an unnamed guest by seat even when there is no stored guest name', () => {
    const { fixture } = open(vi.fn().mockReturnValue(of({
      ...initial,
      whitePlayer: { displayName: null, isGuest: true },
    })));
    fixture.detectChanges();
    const players: HTMLElement = fixture.nativeElement.querySelector('.game-players');

    expect([...players.querySelectorAll('dt')].map(cell => cell.textContent)).toEqual(['White', 'Black']);
    expect(players.querySelector('dd strong')?.textContent).toBe('Unknown player');
    expect(players.querySelector('dd .guest-badge')?.textContent).toBe('Guest');
    expect(players.querySelectorAll('dd')[1].textContent?.trim()).toBe('BlackKnight');
  });

  it('shows the badge only on the guest seat when the display names match', () => {
    const { fixture } = open(vi.fn().mockReturnValue(of({
      ...initial,
      blackPlayer: { displayName: initial.whitePlayer.displayName, isGuest: true },
    })));
    fixture.detectChanges();
    const players: HTMLElement = fixture.nativeElement.querySelector('.game-players');
    const [white, black] = players.querySelectorAll('dd');

    expect(white.textContent?.trim()).toBe('WhiteKnight');
    expect(black.querySelector('strong')?.textContent).toBe('WhiteKnight');
    expect(black.querySelector('.guest-badge')?.textContent).toBe('Guest');
    expect(black.textContent?.trim()).toMatch(/^WhiteKnight\s+Guest$/);
  });

  it('reads the current board after a revision conflict without resending the move', () => {
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockResolvedValue(undefined);
    const latest = { ...initial, game: { ...game, revision: 23 }, legalMoves: [] };
    const board = vi.fn().mockReturnValueOnce(of(initial)).mockReturnValue(of(latest));
    const move = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { fixture, page, sync } = open(board, move);
    fixture.detectChanges();
    page.select('a7');
    page.select('a8');
    page.play('a7a8q');
    expect(move).toHaveBeenCalledTimes(1);
    expect(board).toHaveBeenLastCalledWith(id, { revision: 22, ply: 0 });
    expect(page.game()?.revision).toBe(23);
    expect(page.promotion()).toEqual([]);
    expect(sync.commandError()).toContain('The game changed');
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.moving-piece')).toBeNull();
    expect(play).not.toHaveBeenCalled();
  });

  it('opens a finished game once and explains a resignation draw', () => {
    vi.useFakeTimers();
    const finished: Game = {
      ...game, status: 'Finished', sideToMove: null, endReason: 'ResignationNoPossibleMate',
    };
    const board = vi.fn().mockReturnValue(of({ ...initial, game: finished, legalMoves: [] }));
    const { page, watch } = open(board);

    expect(page.status()).toBe('Draw · Insufficient mating material after resignation');
    expect(watch).not.toHaveBeenCalled();
    window.dispatchEvent(new Event('online'));
    vi.advanceTimersByTime(45000);
    expect(board).toHaveBeenCalledTimes(1);
  });

  it.each([-20, 20])('hides rematch actions at the server deadline with a %i-minute browser clock offset', offset => {
    vi.useFakeTimers();
    vi.setSystemTime(Date.parse(game.serverTime) + offset * 60_000);
    const updates = new Subject<number | null>();
    const finished: Game = {
      ...game, status: 'Finished', sideToMove: null, rematchOfferedBy: 'Black',
      rematchExpiresAt: '2026-01-01T00:00:05Z',
    };
    const board = vi.fn().mockReturnValueOnce(of({ ...initial, game: finished, legalMoves: [] }))
      .mockReturnValue(of(null));
    const { fixture, sync } = open(board, undefined, updates);
    fixture.detectChanges();
    const acceptButton = () => [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')]
      .find(button => button.textContent === 'Accept rematch');

    expect(acceptButton()?.disabled).toBe(false);
    expect(fixture.nativeElement.querySelector('time')?.textContent).toBe('Expires in 0:05');
    expect(updates.observed).toBe(true);
    vi.advanceTimersByTime(5000);
    fixture.detectChanges();
    expect(acceptButton()).toBeUndefined();
    expect(sync.submit({ kind: 'rematch', action: 'accept' })).toBe(false);

    vi.advanceTimersByTime(15000);
    expect(board).toHaveBeenLastCalledWith(id, { revision: finished.revision, ply: 0 });
    expect(updates.observed).toBe(false);
    const reads = board.mock.calls.length;
    vi.advanceTimersByTime(45000);
    expect(board).toHaveBeenCalledTimes(reads);
  });

  it('discovers a late rematch acceptance through the final read when SignalR missed it', () => {
    vi.useFakeTimers();
    vi.setSystemTime(Date.parse(game.serverTime) + 20 * 60_000);
    const updates = new Subject<number | null>();
    const finished: Game = {
      ...game, status: 'Finished', sideToMove: null, rematchOfferedBy: 'Black',
      rematchExpiresAt: '2026-01-01T00:00:05Z',
    };
    const accepted: Game = { ...finished, revision: 23, rematchGameId: 'rematch' };
    const board = vi.fn()
      .mockReturnValueOnce(of({ ...initial, game: finished, legalMoves: [] }))
      .mockReturnValueOnce(of(null))
      .mockReturnValueOnce(of({ ...initial, game: accepted, legalMoves: [] }));
    const { fixture, sync } = open(board, undefined, updates);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    vi.advanceTimersByTime(5000);
    expect(sync.canRematch()).toBe(false);
    expect(updates.observed).toBe(true);
    vi.advanceTimersByTime(15000);
    expect(sync.startedRematch()).toBe('rematch');
    expect(updates.observed).toBe(false);
    fixture.detectChanges();
    expect(navigate).toHaveBeenCalledExactlyOnceWith(['/games', 'rematch']);
  });

  it('requests the authoritative result when the running clock expires', () => {
    vi.useFakeTimers();
    const serverNow = Date.parse('2026-01-01T00:00:00Z');
    const clock = {
      timeControl: 'Blitz5' as const, whiteMilliseconds: 300000, blackMilliseconds: 300000,
      turnDeadline: new Date(serverNow + 1000).toISOString(), serverTime: new Date(serverNow).toISOString(),
    };
    const board = vi.fn().mockReturnValueOnce(of({ ...initial, game: { ...game, clock } }))
      .mockReturnValueOnce(of({
        ...initial, legalMoves: [],
        game: {
          ...game, revision: 23, status: 'Finished', winner: 'Black', endReason: 'Timeout', sideToMove: null,
          clock: { ...clock, whiteMilliseconds: 0, turnDeadline: null },
        },
      }));
    const { page } = open(board);

    vi.advanceTimersByTime(1000);
    expect(page.status()).toBe('Your turn');
    vi.advanceTimersByTime(50);
    expect(board).toHaveBeenLastCalledWith(id, { revision: 22, ply: 0 });
    expect(page.status()).toBe('Black wins · Time expired');
  });

  it('reloads after an invitation conflict and stops watching when the invitation is closed', () => {
    vi.useFakeTimers();
    const updates = new Subject<number | null>();
    const pending: Game = { ...game, status: 'Pending', revision: 0, sideToMove: null };
    const declined: Game = { ...pending, status: 'Declined', revision: 1 };
    const board = vi.fn().mockReturnValueOnce(of({ ...initial, game: pending, legalMoves: [] }))
      .mockReturnValueOnce(of({ ...initial, game: declined, legalMoves: [] }));
    const updateInvitation = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { page, sync } = open(board, undefined, updates, undefined, updateInvitation);

    expect(updates.observed).toBe(true);
    expect(sync.submit({ kind: 'invitation', action: 'cancel' })).toBe(true);
    expect(updateInvitation).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ id, revision: 0 }), 'cancel');
    expect(board).toHaveBeenLastCalledWith(id, { revision: 0, ply: 0 });
    expect(page.status()).toBe('Invitation declined');
    expect(sync.commandError()).toBe('The invitation changed. Check its current status.');
    expect(sync.canAct()).toBe(false);
    expect(updates.observed).toBe(false);

    window.dispatchEvent(new Event('online'));
    vi.advanceTimersByTime(45000);
    expect(board).toHaveBeenCalledTimes(2);
  });

  it('reads the board at the invitation deadline and shows the server expiry', () => {
    vi.useFakeTimers();
    vi.setSystemTime(Date.parse(game.serverTime) - 20 * 60_000);
    const pending: Game = {
      ...game, status: 'Pending', revision: 0, sideToMove: null,
      invitationExpiresAt: '2026-01-01T00:00:05Z',
    };
    const expired: Game = { ...pending, status: 'Expired', revision: 1 };
    const expiryRead = new Subject<GameBoard>();
    const board = vi.fn().mockReturnValueOnce(of({ ...initial, game: pending, legalMoves: [] }))
      .mockReturnValueOnce(expiryRead);
    const { page, sync } = open(board);

    vi.advanceTimersByTime(4999);
    expect(board).toHaveBeenCalledTimes(1);
    expect(sync.canAct()).toBe(true);

    vi.advanceTimersByTime(1);
    expect(board).toHaveBeenLastCalledWith(id, { revision: 0, ply: 0 });
    expect(sync.canAct()).toBe(false);
    expect(sync.submit({ kind: 'invitation', action: 'cancel' })).toBe(false);
    expiryRead.next({ ...initial, game: expired, legalMoves: [] });
    expect(page.status()).toBe('Invitation expired');

    vi.advanceTimersByTime(45000);
    expect(board).toHaveBeenCalledTimes(2);
  });

  it('leaves the live search indicator to the session when an invitation expires', () => {
    const expired: Game = { ...game, status: 'Expired', revision: 1, sideToMove: null };
    const board = vi.fn().mockReturnValue(of({ ...initial, game: expired, legalMoves: [] }));
    const { fixture, sync, currentQuickPlayTicket } = open(board, undefined, undefined, undefined, undefined, undefined,
      { playerId: 'black' });
    fixture.detectChanges();
    expect(sync.game()?.status).toBe('Expired');
    expect(currentQuickPlayTicket).not.toHaveBeenCalled();
  });

  it('reports that the sender is reserved when the recipient still has a waiting ticket', () => {
    const pending: Game = {
      ...game, status: 'Pending', revision: 0, sideToMove: null, invitationExpiresAt: '2026-01-01T00:00:05Z',
    };
    const ticket: QuickPlayTicket = {
      id: 'search', status: 'Waiting', enqueuedAt: game.serverTime, expiresAt: '2026-01-01T00:00:45Z',
      offer: null, gameId: null,
    };
    const board = vi.fn().mockReturnValue(of({ ...initial, game: pending, legalMoves: [] }));
    const accept = vi.fn().mockReturnValue(throwError(() =>
      new HttpErrorResponse({ status: 409, error: { code: 'PlayerReserved' } })));
    const { sync } = open(board, undefined, undefined, undefined, accept, undefined, { playerId: 'black', ticket });

    expect(sync.submit({ kind: 'invitation', action: 'accept' })).toBe(true);
    expect(sync.showReadyCheck()).toBe(false);
    expect(sync.commandError()).toContain('The sender is confirming a Quick Play match.');
    expect(sync.game()?.status).toBe('Pending');
  });

  it('stops background reads after reconnecting and discovering the final result', () => {
    vi.useFakeTimers();
    const updates = new Subject<number | null>();
    const finished: Game = {
      ...game, status: 'Finished', revision: 23, sideToMove: null, endReason: 'DrawAgreement',
    };
    const board = vi.fn().mockReturnValueOnce(of(initial)).mockReturnValueOnce(of(null))
      .mockReturnValue(of({ ...initial, game: finished, legalMoves: [] }));
    const { page, sync } = open(board, undefined, updates);

    expect(updates.observed).toBe(true);
    vi.advanceTimersByTime(15000);
    expect(board).toHaveBeenCalledTimes(2);
    expect(page.game()?.status).toBe('Active');

    updates.next(null);
    expect(board).toHaveBeenLastCalledWith(id, { revision: 22, ply: 0 });
    expect(page.game()).toMatchObject({ id, revision: finished.revision, status: 'Finished', endReason: 'DrawAgreement' });
    expect(updates.observed).toBe(false);
    expect(sync.canAct()).toBe(false);

    updates.next(24);
    window.dispatchEvent(new Event('online'));
    vi.advanceTimersByTime(45000);
    expect(board).toHaveBeenCalledTimes(3);
  });

  it('reads after reconnect and lets a newer notification supersede an in-flight read', () => {
    const updates = new Subject<number | null>();
    const delayed = new Subject<GameBoard>();
    const move = vi.fn();
    const board = vi.fn()
      .mockReturnValueOnce(of(initial))
      .mockReturnValueOnce(delayed)
      .mockReturnValueOnce(of({ ...initial, game: { ...game, revision: 24 } }))
      .mockReturnValueOnce(of({ ...initial, game: { ...game, revision: 25 } }));
    const { page } = open(board, move, updates);

    updates.next(23);
    updates.next(23);
    updates.next(24);
    delayed.next({ ...initial, game: { ...game, revision: 23 } });
    updates.next(23);
    expect(page.game()?.revision).toBe(24);
    expect(board).toHaveBeenCalledTimes(3);

    updates.next(null);
    expect(board).toHaveBeenLastCalledWith(id, { revision: 24, ply: 0 });
    expect(page.game()?.revision).toBe(25);
    expect(move).not.toHaveBeenCalled();
  });

  it('ignores a previous game command that finishes after navigation', () => {
    const nextId = '81e318fb-8db7-4262-ad80-780ce7e343fc';
    const nextBoard = { ...initial, game: { ...game, id: nextId, revision: 0 } };
    const params = new BehaviorSubject(convertToParamMap({ id }));
    const pendingMove = new Subject<Game>();
    const move = vi.fn().mockReturnValue(pendingMove);
    const board = vi.fn().mockReturnValueOnce(of(initial)).mockReturnValueOnce(of(nextBoard));
    const { page, sync } = open(board, move, NEVER, params);

    page.play('a7a8q');
    expect(sync.updating()).toBe(true);
    params.next(convertToParamMap({ id: nextId }));
    expect(board).toHaveBeenLastCalledWith(nextId, undefined);

    pendingMove.error(new HttpErrorResponse({ status: 409 }));
    expect(page.game()?.id).toBe(nextId);
    expect(sync.updating()).toBe(false);
    expect(sync.commandError()).toBeNull();
    expect(board).toHaveBeenCalledTimes(2);
  });
});

import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import {
  catchError, distinctUntilChanged, EMPTY, filter, finalize, fromEvent, ignoreElements, map, merge,
  Observable, of, Subject, switchMap, take, takeUntil, tap, throwError, timer,
} from 'rxjs';
import { AuthSession } from '../identity/auth-session';
import { GameLiveUpdates } from './game-live-updates';
import {
  Game, GameClock, GameFinishingAction, gameIdPattern, GameInvitationAction, GameRematchAction, GameState,
  gameStartConflict, LiveMove, turnRemaining,
} from './game.models';
import { GamesApi } from './games-api';
import { guestGames } from './guest-games';
import { applyBoardResponse, LiveGameBoard } from './live-game-board';
import { BoardResponse, MoveKind } from './protobuf/live_game_board_v1_pb';
import { deadlineFromServer, remainingUntil, ServerDeadline } from './server-deadline';

type BoardError = 'invalid-link' | 'sign-in-required' | 'not-found' | 'connection';
type BoardActivity = 'idle' | 'sending' | 'refreshing';
type BoardDeadline = { kind: 'invitation' | 'rematch'; time: ServerDeadline };
type InvitationConflict = { showReadyCheck: true } | { message: string };
const boardPollInterval = 15000;
export type GameBoardCommand = { kind: 'move'; move: string }
  | { kind: 'invitation'; action: GameInvitationAction }
  | { kind: 'rematch'; action: GameRematchAction }
  | GameFinishingAction;

@Injectable()
export class GameBoardSync {
  private readonly api = inject(GamesApi);
  private readonly liveUpdates = inject(GameLiveUpdates);
  private readonly session = inject(AuthSession);
  private readonly guest = inject(guestGames);
  private readonly window = inject(DOCUMENT).defaultView!;
  private readonly destroyRef = inject(DestroyRef);
  private readonly refreshRequests = new Subject<void>();
  private readonly liveMove = new Subject<LiveMove>();
  private readonly stopUpdates = new Subject<void>();
  private readonly id = signal('');
  private readonly snapshot = signal<LiveGameBoard | null>(null);
  private readonly activity = signal<BoardActivity>('idle');
  private readonly readError = signal<BoardError | null>(null);
  private readonly actionError = signal<string | null>(null);
  private readonly player = signal<string | null>(null);
  private readonly playerLoadFailed = signal(false);
  private readonly actionDeadline = signal<BoardDeadline | null>(null);
  private readonly deadlineElapsed = signal(false);
  private readonly acceptedRematch = signal<string | null>(null);
  private readonly readyCheckRequired = signal(false);
  // A response belongs to the current route and must not predate the latest command.
  private requestVersion = 0;

  readonly gameId = this.id.asReadonly();
  readonly liveMoves = this.liveMove.asObservable();
  readonly board = this.snapshot.asReadonly();
  readonly game = computed(() => this.board()?.game);
  readonly boardError = this.readError.asReadonly();
  readonly commandError = this.actionError.asReadonly();
  readonly playerId = this.player.asReadonly();
  readonly playerError = this.playerLoadFailed.asReadonly();
  readonly sessionUnavailable = computed(() => !this.guest && this.session.state() === 'unavailable');
  readonly updating = computed(() => this.activity() !== 'idle');
  readonly startedRematch = this.acceptedRematch.asReadonly();
  readonly showReadyCheck = this.readyCheckRequired.asReadonly();
  private readonly isOpen = computed(() => {
    const status = this.game()?.status;
    return status === 'Pending' || status === 'Active';
  });
  private readonly readyToAct = computed(() => !!this.player() && !this.updating()
    && !this.readError() && !this.sessionUnavailable());
  readonly invitationDeadline = computed(() => this.deadlineFor('invitation'));
  readonly rematchDeadline = computed(() => this.deadlineElapsed() ? null : this.deadlineFor('rematch'));
  readonly canAct = computed(() => this.isOpen() && this.readyToAct()
    && (!this.invitationDeadline() || !this.deadlineElapsed()));
  readonly canRematch = computed(() => !!this.rematchDeadline() && this.readyToAct());

  constructor() {
    this.loadPlayer();
    inject(ActivatedRoute).paramMap.pipe(
      map(params => params.get('id')?.toLowerCase() ?? ''),
      distinctUntilChanged(),
      switchMap(id => this.watchBoard(id)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe();
  }

  retry(): void {
    if (this.playerLoadFailed()) {
      this.loadPlayer();
    }
    this.refreshRequests.next();
  }

  submit(command: GameBoardCommand): boolean {
    const game = this.game();
    const rematch = command.kind === 'rematch';
    const deadline = this.deadlineFor(rematch ? 'rematch' : 'invitation');
    const allowed = rematch ? this.canRematch() : this.canAct();
    if (!game || !allowed || (deadline && remainingUntil(deadline) <= 0)) {
      return false;
    }
    const version = ++this.requestVersion;
    this.activity.set('sending');
    this.actionError.set(null);
    this.send(game, command).pipe(
      catchError((error: HttpErrorResponse) => {
        const recovery = command.kind === 'invitation' && command.action === 'accept'
          ? this.invitationConflict(error.error?.code) : null;
        if (!recovery) {
          return throwError(() => error);
        }
        return recovery.pipe(
          tap(conflict => {
            if (version !== this.requestVersion) {
              return;
            }
            if ('showReadyCheck' in conflict) {
              this.readyCheckRequired.set(true);
            } else {
              this.actionError.set(conflict.message);
            }
          }),
          ignoreElements(),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        if (!this.destroyRef.destroyed && version === this.requestVersion) {
          // Even a failed response can belong to a command the server committed.
          this.activity.set('refreshing');
          this.refreshRequests.next();
        }
      }),
    ).subscribe({
      error: (error: HttpErrorResponse) => {
        if (version === this.requestVersion) {
          const changed = command.kind === 'invitation'
            ? 'The invitation changed. Check its current status.' : 'The game changed. Check the current position.';
          this.actionError.set(gameStartConflict(error.error?.code) ?? (error.error?.code === 'DrawClaimUnavailable' ? 'That draw claim is unavailable.'
            : error.status === 410 ? (command.kind === 'rematch' ? 'The rematch window has closed.' : 'This invitation has expired.')
            : error.status === 409 ? changed
            : error.status === 422 ? 'That move is illegal in the current position.'
            : 'Could not confirm the action. Check the updated board before trying again.'));
        }
      },
    });
    return true;
  }

  private invitationConflict(code: string | undefined): Observable<InvitationConflict> | null {
    if (code === 'PlayerReserved') {
      return this.api.currentQuickPlayTicket().pipe(
        map(ticket => ticket?.status === 'Offered' ? { showReadyCheck: true as const }
          : { message: 'The sender is confirming a Quick Play match. This invitation stays open until it expires.' }),
        catchError(() => of({ message: 'A Quick Play match needs confirmation. Check My games and try again.' })),
      );
    }
    if (code === 'PlayerAlreadyPlaying') {
      return this.api.list('Active', null).pipe(
        map(page => ({ message: page.items.length
          ? 'You already have an active game. Open it from My games.'
          : 'The sender is already playing. This invitation stays open until it expires.' })),
        catchError(() => of({ message: gameStartConflict(code)! })),
      );
    }
    return null;
  }

  private watchBoard(id: string): Observable<LiveGameBoard | null> {
    this.id.set(id);
    this.requestVersion++;
    this.snapshot.set(null);
    this.actionDeadline.set(null);
    this.deadlineElapsed.set(false);
    this.acceptedRematch.set(null);
    this.readyCheckRequired.set(false);
    this.activity.set('idle');
    this.actionError.set(null);
    this.readError.set(gameIdPattern.test(id) ? null : 'invalid-link');
    if (this.readError()) {
      return EMPTY;
    }

    const firstRead = new Subject<void>();
    const deadlineChanges = new Subject<BoardDeadline | null>();
    const turnClock = new Subject<GameClock | null>();
    const deadlineExpiry = deadlineChanges.pipe(
      switchMap(deadline => deadline ? timer(Math.max(0, Math.ceil(remainingUntil(deadline.time)))).pipe(
        tap(() => this.deadlineElapsed.set(true)),
        // Keep watching long enough to discover a rematch accepted just before expiry.
        switchMap(() => deadline.kind === 'rematch'
          ? timer(Math.max(0, Math.ceil(remainingUntil(deadline.time)) + boardPollInterval)) : of(null)),
      ) : EMPTY),
    );
    const clockExpiry = turnClock.pipe(
      distinctUntilChanged((previous, current) => previous?.turnDeadline === current?.turnDeadline),
      switchMap(clock => clock?.turnDeadline ? timer(Math.max(0, turnRemaining(clock)) + 50) : EMPTY),
    );
    // A subscription handshake or reconnect can catch up by just one move.
    const revisions = this.watchRevisions(id, firstRead).pipe(map(revision => revision !== null));
    const live = merge(this.refreshRequests, deadlineExpiry, clockExpiry,
      timer(boardPollInterval, boardPollInterval)).pipe(map(() => true));
    const online = fromEvent(this.window, 'online').pipe(map(() => false));
    return merge(revisions, live, online, of(false)).pipe(
      filter(() => this.activity() !== 'sending' && !this.sessionUnavailable()),
      switchMap(isLive => this.readBoard(id, firstRead, deadlineChanges, turnClock, isLive && !this.readError())),
      takeUntil(this.stopUpdates),
    );
  }

  private watchRevisions(id: string, firstRead: Observable<void>): Observable<number | null> {
    let latestNotification = -1;
    return firstRead.pipe(
      take(1),
      switchMap(() => this.guest ? this.liveUpdates.watch(id, () => this.api.guestLiveProof()) : this.liveUpdates.watch(id)),
      filter(revision => {
        if (revision === null) {
          return true;
        }
        if (revision <= Math.max(latestNotification, this.game()?.revision ?? -1)) {
          return false;
        }
        latestNotification = revision;
        return true;
      }),
    );
  }

  private readBoard(id: string, firstRead: Subject<void>,
    deadlineChanges: Subject<BoardDeadline | null>, turnClock: Subject<GameClock | null>, isLive: boolean,
  ): Observable<LiveGameBoard | null> {
    const version = this.requestVersion;
    const readStartedAt = performance.now();
    const current = this.snapshot();
    const cursor = current ? { revision: current.game.revision, ply: current.moves.length } : undefined;
    let move: LiveMove | undefined;
    return this.api.board(id, cursor).pipe(
      // Decoding a valid update now advances the shared position.
      filter(() => version === this.requestVersion),
      map(response => {
        const board = response === null && current ? null : this.decodeBoard(id, current, response);
        if (isLive && response?.frames.length === 1) {
          const frame = response.frames[0];
          move = { move: frame.move, castling: frame.kind === MoveKind.CASTLING };
        }
        return board;
      }),
      catchError((error: unknown) => {
        if (!current || error instanceof HttpErrorResponse || version !== this.requestVersion) {
          return throwError(() => error);
        }
        return this.api.board(id).pipe(
          filter(() => version === this.requestVersion),
          map(response => this.decodeBoard(id, current, response?.snapshot ? response : null)),
        );
      }),
      tap(board => {
        if (version !== this.requestVersion) {
          return;
        }
        const previous = this.game();
        if (board && board !== this.snapshot()) {
          const game = board.game;
          const deadline = this.readDeadline(game);
          this.actionDeadline.set(deadline);
          this.deadlineElapsed.set(deadline !== null && remainingUntil(deadline.time) <= 0);
          this.snapshot.set(board);
          if (move) {
            this.liveMove.next(move);
          }
          deadlineChanges.next(deadline);
          turnClock.next(game.clock);
          if (previous && !previous.rematchGameId && game.rematchGameId) {
            this.acceptedRematch.set(game.rematchGameId);
          }
        }
        this.readError.set(null);
        this.activity.set('idle');
        const game = this.game();
        const rematch = this.deadlineFor('rematch');
        // A read started before expiry may have missed a later acceptance.
        const watchingRematch = rematch && readStartedAt < rematch.monotonicAt + boardPollInterval;
        if (game && !this.isOpen() && !watchingRematch) {
          this.stopUpdates.next();
        } else {
          firstRead.next();
        }
      }),
      catchError((error: HttpErrorResponse) => {
        // Without an access token, GamesApi returns 401 even when the session can still be restored.
        if (version === this.requestVersion && !this.sessionUnavailable()) {
          this.readError.set(error.status === 401 ? 'sign-in-required'
            : error.status === 404 ? 'not-found' : 'connection');
          if (error.status === 401 || error.status === 404) {
            this.snapshot.set(null);
            this.stopUpdates.next();
          }
        }
        return EMPTY;
      }),
    );
  }

  private decodeBoard(id: string, current: LiveGameBoard | null, response: BoardResponse | null): LiveGameBoard {
    const board = response ? applyBoardResponse(current, id, response) : null;
    if (!board) {
      throw new Error('Could not apply the board response.');
    }
    return board;
  }

  private readDeadline(game: GameState): BoardDeadline | null {
    const kind = game.status === 'Pending' ? 'invitation' : 'rematch';
    const expiresAt = kind === 'invitation' ? game.invitationExpiresAt : game.rematchExpiresAt;
    const time = deadlineFromServer(expiresAt, game.serverTime, performance.now());
    return time && !game.rematchGameId ? { kind, time } : null;
  }

  private deadlineFor(kind: BoardDeadline['kind']): ServerDeadline | null {
    const deadline = this.actionDeadline();
    return deadline?.kind === kind ? deadline.time : null;
  }

  private send(game: GameState, command: GameBoardCommand): Observable<Game> {
    switch (command.kind) {
      case 'move': return this.api.move(game, command.move);
      case 'invitation': return this.api.updateInvitation(game, command.action);
      case 'rematch': return this.api.updateRematch(game, command.action);
      default: return this.api.finish(game, command);
    }
  }

  private loadPlayer(): void {
    this.playerLoadFailed.set(false);
    this.api.me().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: player => this.player.set(player.userId),
      error: () => this.playerLoadFailed.set(true),
    });
  }
}

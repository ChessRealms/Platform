import { DOCUMENT } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { fromBinary } from '@bufbuild/protobuf';
import { defer, EMPTY, filter, firstValueFrom, map, Observable, switchMap, tap } from 'rxjs';
import { AuthSession } from '../identity/auth-session';
import { IdentityApiClient } from '../identity/identity-api.client';
import { CurrentUser } from '../identity/identity-api.models';
import { GameReplay } from './game-replay.models';
import { guestGames } from './guest-games';
import {
  Game, GameFinishingAction, GameInvitationAction, GameListFilter, GameListPage, GameRematchAction, GameState,
  GameTimeControl, PrivateLobby,
} from './game.models';
import { QuickPlaySearch, QuickPlayState, QuickPlayTicket } from './quick-play.models';
import { BoardResponse, BoardResponseSchema } from './protobuf/live_game_board_v1_pb';

export type GameCreationOptions = { requestId: string; timeControl?: GameTimeControl };
type PlayerProfile = Pick<CurrentUser, 'userId' | 'username'>;
const guestRequest = { headers: { 'X-ChessRealms-Web': '1' }, timeout: 10000 };
export type GameCreation = GameCreationOptions & (
  { opponentUsername: string; opponentId?: never } | { opponentId: string; opponentUsername?: never }
);

@Injectable()
export class GamesApi {
  private readonly http = inject(HttpClient);
  private readonly session = inject(AuthSession);
  private readonly login = this.session.loginKey();
  private readonly identity = inject(IdentityApiClient);
  private readonly guest = inject(guestGames);
  private readonly browser = inject(DOCUMENT).defaultView!;

  me(): Observable<PlayerProfile> {
    return this.guest ? this.http.get<PlayerProfile>('/api/guests/session', guestRequest)
      : this.authorized(token => this.identity.me(token));
  }

  prepareGuest(lobbyId: string, displayName: string): Observable<PlayerProfile> {
    return defer(() => {
      const create = () => firstValueFrom(this.http.post<PlayerProfile>(
        '/api/guests/session', { lobbyId, displayName }, guestRequest));
      // Serialize initial cookie creation across tabs when the browser provides Web Locks.
      return this.browser.navigator.locks?.request('chessrealms.guest-session', create) ?? create();
    });
  }

  async guestLiveProof(): Promise<string> {
    const response = await firstValueFrom(this.http.get<{ accessToken: string }>('/api/guests/session/live', guestRequest));
    return response.accessToken;
  }

  create(attempt: GameCreation): Observable<Game> {
    return this.authorized(token =>
      this.http.post<Game>('/api/games', attempt, this.options(token)));
  }

  readQuickPlay(): Observable<QuickPlayState> {
    return this.authorized(token => this.http.get<QuickPlayTicket>('/api/quick-play', {
      ...this.options(token), observe: 'response',
    })).pipe(
      map(response => ({
        ticket: response.body,
        serverTime: response.headers.get('X-Quick-Play-Server-Time'),
        cooldownUntil: response.headers.get('X-Quick-Play-Cooldown-Until'),
      })),
    );
  }

  currentQuickPlayTicket(): Observable<QuickPlayTicket | null> {
    return this.readQuickPlay().pipe(map(state => state.ticket));
  }

  joinQuickPlay(search: QuickPlaySearch): Observable<QuickPlayTicket> {
    return this.authorized(token => this.http.post<QuickPlayTicket>('/api/quick-play', search, this.options(token)));
  }

  updateQuickPlay(id: string, action: 'heartbeat' | 'cancel', observedOfferId?: string): Observable<QuickPlayTicket> {
    return this.authorized(token => this.http.post<QuickPlayTicket>(`/api/quick-play/${encodeURIComponent(id)}/${action}`,
      null, {
        ...this.options(token),
        params: observedOfferId ? { observedOfferId } : {},
      }));
  }

  respondToQuickPlay(id: string, action: 'accept' | 'decline'): Observable<QuickPlayTicket> {
    return this.authorized(token => this.http.post<QuickPlayTicket>(
      `/api/quick-play/offers/${encodeURIComponent(id)}/${action}`, null, this.options(token)));
  }

  list(status: GameListFilter, before: string | null): Observable<GameListPage> {
    return this.authorized(token => this.http.get<GameListPage>('/api/games', {
      ...this.options(token),
      params: before ? { status, before } : { status },
    }));
  }

  createLobby(attempt: GameCreationOptions): Observable<PrivateLobby> {
    return this.authorized(token => this.http.post<PrivateLobby>('/api/lobbies', attempt, this.options(token)));
  }

  lobby(id: string): Observable<PrivateLobby> {
    const url = `/api/lobbies/${encodeURIComponent(id)}`;
    return this.guest ? this.http.get<PrivateLobby>(`${url}/guest`, guestRequest)
      : this.authorized(token => this.http.get<PrivateLobby>(url, this.options(token)));
  }

  updateLobby(lobby: PrivateLobby, action: 'join' | 'cancel'): Observable<PrivateLobby> {
    return this.authorized(token => this.http.post<PrivateLobby>(`/api/lobbies/${encodeURIComponent(lobby.id)}/${action}`,
      { expectedRevision: lobby.revision }, this.options(token)));
  }

  board(id: string, cursor?: { revision: number; ply: number }): Observable<BoardResponse | null> {
    return this.authorized(token => {
      const options = this.options(token);
      return this.http.get(`/api/games/${encodeURIComponent(id)}/board`, {
        ...options,
        headers: { ...options.headers, Accept: 'application/protobuf' },
        params: cursor ? { afterRevision: cursor.revision, afterPly: cursor.ply } : {},
        responseType: 'arraybuffer',
      }).pipe(map(body => body ? fromBinary(BoardResponseSchema, new Uint8Array(body)) : null));
    });
  }

  replay(id: string): Observable<GameReplay> {
    return this.authorized(token => this.http.get<GameReplay>(`/api/games/${encodeURIComponent(id)}/replay`,
      this.options(token)));
  }

  downloadPgn(id: string): Observable<Blob> {
    return this.authorized(token => this.http.get(`/api/games/${encodeURIComponent(id)}/pgn`, {
      ...this.options(token), responseType: 'blob',
    }));
  }

  updateInvitation(game: GameState, action: GameInvitationAction): Observable<Game> {
    return this.authorized(token => this.http.post<Game>(`/api/games/${encodeURIComponent(game.id)}/${action}`,
      { expectedRevision: game.revision }, this.options(token)));
  }

  updateRematch(game: GameState, action: GameRematchAction): Observable<Game> {
    return this.authorized(token => this.http.post<Game>(`/api/games/${encodeURIComponent(game.id)}/rematch/${action}`,
      { expectedRevision: game.revision }, this.options(token)));
  }

  move(game: GameState, move: string): Observable<Game> {
    return this.authorized(token => this.http.post<Game>(`/api/games/${encodeURIComponent(game.id)}/moves`,
      { move, expectedRevision: game.revision }, this.options(token)));
  }

  finish(game: GameState, action: GameFinishingAction): Observable<Game> {
    const path = action.kind === 'resign' ? 'resign' : `draw/${action.kind}`;
    const body = action.kind === 'claim'
      ? { expectedRevision: game.revision, reason: action.reason, intendedMove: action.intendedMove }
      : { expectedRevision: game.revision };
    return this.authorized(token => this.http.post<Game>(`/api/games/${encodeURIComponent(game.id)}/${path}`,
      body, this.options(token)));
  }

  private authorized<T>(request: (token: string) => Observable<T>): Observable<T> {
    if (this.guest) {
      return request('');
    }
    return defer(() => this.session.getAccessToken(this.login)).pipe(switchMap(token => {
      if (this.login !== this.session.loginKey()) {
        return EMPTY;
      }
      if (!token) {
        throw new HttpErrorResponse({ status: 401 });
      }
      return request(token).pipe(filter(() => this.login === this.session.loginKey()));
    }));
  }

  private options(token: string) {
    return this.guest ? guestRequest : { headers: { Authorization: `Bearer ${token}` }, timeout: 10000 };
  }
}

import { ParamMap } from '@angular/router';
import { gameIdPattern } from './game.models';

export type InvitationReturn = { gameId: string } | { lobbyId: string } | { replayId: string };

export function invitationReturn(params: ParamMap, gameIdParam = 'gameId'): InvitationReturn | undefined {
  const lobbyId = params.get('lobbyId');
  if (isInvitationId(lobbyId)) {
    return { lobbyId };
  }
  const replayId = params.get('replayId');
  if (isInvitationId(replayId)) {
    return { replayId };
  }
  const gameId = params.get(gameIdParam);
  return isInvitationId(gameId) ? { gameId } : undefined;
}

function isInvitationId(value: unknown): value is string {
  return typeof value === 'string' && gameIdPattern.test(value);
}

export function invitationReturnPath(target: InvitationReturn | undefined): string[] {
  if (!target) {
    return ['/home'];
  }
  if ('lobbyId' in target) {
    return ['/lobbies', target.lobbyId];
  }
  return 'replayId' in target ? ['/games', target.replayId, 'replay'] : ['/games', target.gameId];
}

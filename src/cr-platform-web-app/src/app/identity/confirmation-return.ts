import { DOCUMENT } from '@angular/common';
import { inject, Injectable } from '@angular/core';
import { convertToParamMap } from '@angular/router';
import { gameIdPattern } from '../games/game.models';
import { InvitationReturn, invitationReturn } from '../games/invitation-return';

const storagePrefix = 'chessrealms.confirmation-return.';
// Match the email link's lifetime, independently of the lobby and status session deadlines.
const retentionMs = 24 * 60 * 60 * 1000;

@Injectable({ providedIn: 'root' })
export class ConfirmationReturn {
  private readonly window = inject(DOCUMENT).defaultView;

  remember(userId: string | null | undefined, target: InvitationReturn | undefined): void {
    if (!userId || !gameIdPattern.test(userId) || !target) {
      return;
    }

    try {
      this.window?.localStorage.setItem(storagePrefix + userId.toLowerCase(), JSON.stringify({
        target,
        expiresAt: Date.now() + retentionMs,
      }));
    } catch {
      // The original check-email tab still has the return target in its URL.
    }
  }

  take(userId: string): InvitationReturn | undefined {
    if (!gameIdPattern.test(userId)) {
      return undefined;
    }

    try {
      const storage = this.window?.localStorage;
      const key = storagePrefix + userId.toLowerCase();
      const stored = storage?.getItem(key);
      if (!storage || !stored) {
        return undefined;
      }

      storage.removeItem(key);
      const entry = JSON.parse(stored);
      if (typeof entry?.expiresAt === 'number' && entry.expiresAt > Date.now()
        && entry.target && typeof entry.target === 'object') {
        return invitationReturn(convertToParamMap(entry.target));
      }
    } catch {
      // A missing or unreadable hint does not affect email confirmation.
    }
    return undefined;
  }
}

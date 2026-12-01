import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ConfirmationReturn } from './confirmation-return';

describe('ConfirmationReturn', () => {
  const firstAccount = '3c5b7c41-55d5-4255-b4af-bc7e5119ef71';
  const secondAccount = '8498bbca-4b97-4df7-936d-d98cb30627c7';
  const target = { lobbyId: '42bcf761-1d6b-4c8b-8f08-289eaf3d0410' };

  afterEach(() => {
    localStorage.clear();
    vi.useRealTimers();
  });

  it('retrieves a return only for the confirmed account and consumes it once', () => {
    const returns = TestBed.inject(ConfirmationReturn);
    returns.remember(firstAccount, target);
    returns.remember(secondAccount, { gameId: target.lobbyId });

    expect(returns.take(firstAccount)).toEqual(target);
    expect(returns.take(firstAccount)).toBeUndefined();
    expect(returns.take(secondAccount)).toEqual({ gameId: target.lobbyId });
  });

  it('discards a return after the email link lifetime', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-01T10:00Z'));
    const returns = TestBed.inject(ConfirmationReturn);
    returns.remember(firstAccount, target);
    vi.setSystemTime(new Date('2026-12-02T10:00Z'));

    expect(returns.take(firstAccount)).toBeUndefined();
  });
});

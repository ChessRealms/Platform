import { DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom, map, timeout } from 'rxjs';
import { AuthSession } from './auth-session';
import { IdentityApiClient } from './identity-api.client';
import { LoginSession } from './identity-api.models';

@Component({
  selector: 'cr-login-sessions',
  imports: [DatePipe],
  templateUrl: './login-sessions.html',
  styles: `
    section { margin-top: 2rem; }
    header, li { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; }
    h2 { margin: 0; font-size: 1.2rem; }
    ul { padding: 0; margin: 0.75rem 0 0; list-style: none; }
    li { padding: 0.85rem 0; border-top: 1px solid #3b414b; }
    .dates { flex: 1 0 14rem; }
    .dates p { margin: 0.2rem 0 0; color: #b1b9c5; }
  `,
})
export class LoginSessions implements OnInit {
  readonly loginKey = input.required<string>();

  private readonly auth = inject(AuthSession);
  private readonly api = inject(IdentityApiClient);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly sessions = signal<LoginSession[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly revoked = signal(false);

  ngOnInit(): void {
    void this.update();
  }

  protected async update(sessionId?: string): Promise<void> {
    const listed = this.sessions() ?? [];
    const revoking = sessionId !== undefined;
    if (this.busy() || (revoking && !listed.some(session => session.id === sessionId && !session.isCurrent))) {
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    this.revoked.set(false);
    const login = this.loginKey();
    try {
      const token = await this.auth.getAccessToken(login);
      if (!this.isCurrent(login)) {
        return;
      }
      if (!token) {
        this.error.set('We couldn’t verify your sign-in. Please try again.');
        return;
      }
      const request = sessionId === undefined ? this.api.sessions(token) : this.api.revokeSession(token, sessionId).pipe(
        map(() => listed.filter(session => session.id !== sessionId)),
      );
      const sessions = await firstValueFrom(request.pipe(timeout(10000), takeUntilDestroyed(this.destroyRef)));
      if (this.isCurrent(login)) {
        this.sessions.set(sessions);
        this.revoked.set(revoking);
      }
    } catch {
      if (this.isCurrent(login)) {
        this.error.set(sessionId === undefined ? 'We couldn’t load your sessions. Please try again.'
          : 'We couldn’t revoke that session. Please try again.');
      }
    } finally {
      this.busy.set(false);
    }
  }

  private isCurrent(login: string): boolean {
    return !this.destroyRef.destroyed && this.auth.loginKey() === login;
  }
}

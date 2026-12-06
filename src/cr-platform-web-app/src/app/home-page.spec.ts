import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { HomePage } from './home-page';
import { AuthSession } from './identity/auth-session';
import { LoginSession } from './identity/identity-api.models';

describe('login sessions on the home page', () => {
  const url = '/api/identity/sessions';
  const current: LoginSession = {
    id: 'current', createdAt: '2026-01-01T10:00:00Z', expiresAt: '2026-01-31T10:00:00Z', isCurrent: true,
  };
  const other: LoginSession = {
    id: 'other', createdAt: '2026-01-02T10:00:00Z', expiresAt: '2026-02-01T10:00:00Z', isCurrent: false,
  };
  const another: LoginSession = {
    id: 'another', createdAt: '2026-01-03T10:00:00Z', expiresAt: '2026-02-02T10:00:00Z', isCurrent: false,
  };

  function open() {
    const loginKey = signal<string | null>('first-login');
    TestBed.configureTestingModule({ providers: [
      provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
      { provide: AuthSession, useValue: {
        state: signal('authenticated'), hasSession: signal(true), loginKey,
        getAccessToken: async (key: string) => key === loginKey() ? key + '-token' : null,
      } },
    ] });
    const fixture = TestBed.createComponent(HomePage);
    const page = fixture.nativeElement as HTMLElement;
    const http = TestBed.inject(HttpTestingController);
    const request = (method: 'GET' | 'DELETE', target = url) => vi.waitFor(() => http.expectOne({ method, url: target }));
    const rows = () => [...page.querySelectorAll('li')];
    const render = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    fixture.detectChanges();
    return { fixture, page, http, request, rows, render, loginKey };
  }

  it('labels the current session and removes only the revoked session after the API succeeds', async () => {
    const { request, rows, render, http, page } = open();
    const list = await request('GET');
    expect(list.request.headers.get('Authorization')).toBe('Bearer first-login-token');
    list.flush([current, other, another]);
    await render();

    expect(rows()[0].textContent).toContain('Current session');
    expect(rows()[0].querySelector('button')).toBeNull();
    expect([...rows()[1].querySelectorAll('time')].map(time => time.dateTime)).toEqual([other.createdAt, other.expiresAt]);

    rows()[1].querySelector('button')!.click();
    const revoke = await request('DELETE', url + '/other');
    expect(revoke.request.headers.get('Authorization')).toBe('Bearer first-login-token');
    expect(rows()).toHaveLength(3);
    revoke.flush(null, { status: 204, statusText: 'No Content' });
    await render();

    expect(rows().map(row => row.querySelector('time')?.dateTime)).toEqual([current.createdAt, another.createdAt]);
    expect(page.querySelector('[role="status"]')?.textContent).toBe('Session revoked.');
    http.verify();
  });

  it('can retry a failed list and retains the session when revocation fails', async () => {
    const { request, rows, render, page, http } = open();
    (await request('GET')).flush(null, { status: 503, statusText: 'Service Unavailable' });
    await render();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('load your sessions');

    [...page.querySelectorAll('button')].find(button => button.textContent === 'Refresh sessions')!.click();
    (await request('GET')).flush([current, other]);
    await render();
    expect(page.querySelector('[role="alert"]')).toBeNull();

    rows()[1].querySelector('button')!.click();
    (await request('DELETE', url + '/other')).flush(null, { status: 503, statusText: 'Service Unavailable' });
    await render();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('revoke that session');
    expect(rows()[1].querySelector('button')?.disabled).toBe(false);
    http.verify();
  });

  it('drops the previous login’s rows and cancels its pending request after a login change', async () => {
    const { fixture, loginKey, request, rows, render, http } = open();
    (await request('GET')).flush([current, other]);
    await render();
    rows()[1].querySelector('button')!.click();
    const oldRequest = await request('DELETE', url + '/other');

    loginKey.set('next-login');
    fixture.detectChanges();
    expect(oldRequest.cancelled).toBe(true);
    expect(rows()).toHaveLength(0);
    const list = await request('GET');
    expect(list.request.headers.get('Authorization')).toBe('Bearer next-login-token');
    list.flush([{ ...another, isCurrent: true }]);
    await render();
    expect(rows().map(row => row.querySelector('time')?.dateTime)).toEqual([another.createdAt]);
    http.verify();
  });
});

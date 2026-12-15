import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { DeferBlockState, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { App } from './app';
import { AuthSession } from './identity/auth-session';

describe('App', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([]),
        { provide: AuthSession, useValue: {
          loginKey: signal(null), state: signal('anonymous'), hasSession: signal(false), ensureSession: async () => 'anonymous',
        } },
      ],
    })
      .compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('should render the brand link', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('.brand')?.textContent).toBe('ChessRealms');
  });
});

describe('Quick Play in the application shell', () => {
  it('keeps the same observer through a refresh and cancels it when the login changes', async () => {
    const loginKey = signal<string | null>('first');
    const state = signal('authenticated');
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
        { provide: AuthSession, useValue: {
          loginKey, state, hasSession: () => state() === 'authenticated',
          ensureSession: async () => state(), getAccessToken: async (key: string) => key,
        } },
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(App);
    const openSession = async () => {
      fixture.detectChanges();
      const [panel] = await fixture.getDeferBlocks();
      await panel.render(DeferBlockState.Complete);
      return vi.waitFor(() => http.expectOne('/api/quick-play'));
    };
    const oldRead = await openSession();
    expect(oldRead.request.headers.get('Authorization')).toBe('Bearer first');
    state.set('checking');
    fixture.detectChanges();
    expect(oldRead.cancelled).toBe(false);
    state.set('authenticated');
    loginKey.set('second');
    const newRead = await openSession();
    expect(oldRead.cancelled).toBe(true);
    expect(newRead.request.headers.get('Authorization')).toBe('Bearer second');
    loginKey.set(null);
    fixture.detectChanges();
    expect(newRead.cancelled).toBe(true);
    expect(fixture.nativeElement.querySelector('cr-quick-play')).toBeNull();
    http.verify();
  });
});

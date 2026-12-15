import { Component, computed, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { QuickPlay } from './games/quick-play';
import { AuthSession } from './identity/auth-session';

@Component({
  imports: [QuickPlay, RouterLink, RouterOutlet],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  readonly session = inject(AuthSession);

  // Keep the search alive across route changes, but never across browser logins.
  protected readonly activeLogin = computed(() => {
    const key = this.session.loginKey();
    return key ? [key] : [];
  });

  constructor() {
    void this.session.ensureSession();
  }
}

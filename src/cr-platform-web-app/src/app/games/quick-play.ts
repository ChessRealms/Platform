import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { GamesApi } from './games-api';
import { InvitationCountdown } from './invitation-countdown';
import { QuickPlaySession } from './quick-play-session';

@Component({
  selector: 'cr-quick-play',
  providers: [GamesApi, QuickPlaySession],
  host: { '[class.has-offer]': '!!play.offer()' },
  imports: [InvitationCountdown, RouterLink],
  templateUrl: './quick-play.html',
  styleUrl: './quick-play.css',
})
export class QuickPlay {
  protected readonly play = inject(QuickPlaySession);
}

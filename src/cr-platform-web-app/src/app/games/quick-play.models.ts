export interface QuickPlayTicket {
  id: string;
  status: 'Waiting' | 'Offered' | 'Matched' | 'Cancelled' | 'Expired';
  enqueuedAt: string;
  expiresAt: string;
  gameId: string | null;
  offer: QuickPlayOffer | null;
  observedOfferId?: string | null;
}

export interface QuickPlayOffer {
  id: string;
  deadline: string;
  status: 'Pending' | 'Matched' | 'Declined' | 'Expired' | 'Unavailable';
  yourResponse: 'Accepted' | 'Declined' | 'Missed' | null;
  serverTime: string;
}

export interface QuickPlaySearch {
  requestId: string;
  previousTicketId: string | null;
}

export interface QuickPlayState {
  ticket: QuickPlayTicket | null;
  serverTime: string | null;
  cooldownUntil: string | null;
}

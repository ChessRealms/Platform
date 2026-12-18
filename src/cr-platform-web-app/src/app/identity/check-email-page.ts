import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { finalize, takeWhile, timeout, timer } from 'rxjs';
import { invitationReturn } from '../games/invitation-return';
import { ConfirmationSession } from './confirmation-session';
import { IdentityApiClient } from './identity-api.client';
import { ConfirmationMetadata, ConfirmationSessionResult } from './identity-api.models';

@Component({
  imports: [RouterLink],
  templateUrl: './check-email-page.html',
  host: { '(document:visibilitychange)': 'checkWhenVisible()' },
})
export class CheckEmailPage {
  private readonly api = inject(IdentityApiClient);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly route = inject(ActivatedRoute);
  private readonly metadata = signal<{ deliveryStatus: string; expiresAt: number; resendAt: number | null } | null>(null);
  private readonly now = signal(performance.now());
  private token: string | null = null;
  private nextCheckAt = 0;

  readonly state = signal<'pending' | 'confirmed' | 'expired' | 'unavailable'>('pending');
  readonly operation = signal<'status' | 'resend' | null>(null);
  readonly error = signal<string | null>(null);
  protected get returnTarget() {
    return invitationReturn(this.route.snapshot.queryParamMap);
  }

  readonly resendSeconds = computed(() => {
    const resendAt = this.metadata()?.resendAt;
    return resendAt == null ? 0 : Math.max(0, Math.ceil((resendAt - this.now()) / 1000));
  });
  readonly canResend = computed(() => {
    const metadata = this.metadata();
    return this.state() === 'pending' && !!metadata && metadata.resendAt !== null
      && this.resendSeconds() === 0 && this.operation() === null && this.now() < metadata.expiresAt;
  });
  readonly deliveryMessage = computed(() => {
    switch (this.metadata()?.deliveryStatus) {
      case 'Queued': return 'Your confirmation email is queued.';
      case 'Sent': return 'Check your inbox for the confirmation link.';
      case 'Uncertain': return 'We couldn’t confirm whether the email was sent. Check your inbox before requesting another email.';
      case 'Failed': return 'We couldn’t send the confirmation email.';
      case 'Cancelled': return 'This email was not sent.';
      default: return 'Waiting for the status of your confirmation email.';
    }
  });

  constructor() {
    const initial = inject(ConfirmationSession).take();
    if (!initial?.sessionToken) {
      this.state.set('unavailable');
      return;
    }
    this.token = initial.sessionToken;
    this.applyMetadata(initial);

    timer(0, 1000).pipe(
      takeWhile(() => this.state() === 'pending'),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(() => {
      this.now.set(performance.now());
      if (this.now() >= this.nextCheckAt) {
        this.checkWhenVisible();
      }
    });
  }

  checkWhenVisible(): void {
    if (this.document.visibilityState !== 'hidden') {
      this.checkStatus();
    }
  }

  checkStatus(): void {
    this.request('status');
  }

  resend(): void {
    this.now.set(performance.now());
    if (this.canResend()) {
      this.request('resend');
    }
  }

  private request(operation: 'status' | 'resend'): void {
    if (!this.token || this.operation()) {
      return;
    }

    const startedAt = performance.now();
    this.operation.set(operation);
    if (operation === 'resend') {
      this.error.set(null);
    }
    const response = operation === 'resend'
      ? this.api.resendConfirmation(this.token)
      : this.api.getConfirmationStatus(this.token);

    response.pipe(
      timeout(10000),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        const interval = this.metadata()?.deliveryStatus === 'Queued' && !this.error() ? 3000 : 12000;
        this.nextCheckAt = performance.now() + interval;
        const expiresAt = this.metadata()?.expiresAt;
        if (expiresAt !== undefined && expiresAt > startedAt) {
          // Check at the estimated deadline once, then use the normal interval if the check fails.
          this.nextCheckAt = Math.min(this.nextCheckAt, expiresAt);
        }
        this.operation.set(null);
      }),
    ).subscribe({
      next: result => this.applyResult(result),
      error: error => {
        if (this.state() !== 'pending') {
          return;
        }
        if (error instanceof HttpErrorResponse && error.status === 401 && error.error?.code === 'InvalidSession') {
          this.finish('expired');
        } else if (error instanceof HttpErrorResponse && error.status === 429
          && error.error?.code === 'RateLimited') {
          this.applyResult(error.error);
        } else {
          this.error.set(operation === 'resend'
            ? 'We couldn’t request another email. Check the status before trying again.'
            : 'We couldn’t check the status. Please try again.');
        }
      },
    });
  }

  private applyResult(result: ConfirmationSessionResult): void {
    this.error.set(null);
    if (result.code === 'EmailConfirmed') {
      this.finish('confirmed');
      return;
    }
    if (result.emailConfirmation) {
      this.applyMetadata(result.emailConfirmation);
    }
  }

  private applyMetadata(metadata: ConfirmationMetadata): void {
    const receivedAt = performance.now();
    const serverNow = Date.parse(metadata.serverNow);
    this.now.set(receivedAt);
    this.metadata.set({
      deliveryStatus: metadata.deliveryStatus,
      expiresAt: receivedAt + (Date.parse(metadata.expiresAt) - serverNow),
      resendAt: metadata.resendAvailableAt === null
        ? null : receivedAt + (Date.parse(metadata.resendAvailableAt) - serverNow),
    });
  }

  private finish(state: 'confirmed' | 'expired'): void {
    this.token = null;
    this.state.set(state);
  }
}

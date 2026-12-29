import { ChangeDetectionStrategy, Component, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, of, switchMap, takeWhile, tap, timer } from 'rxjs';
import { Payment, PaymentService } from '../../core/payment.service';
import { formatDateTime, problemMessage } from '../../core/support';

const POLL_MS = 3000;
const MAX_POLLS = 40;

@Component({
  selector: 'app-payment-result',
  imports: [RouterLink, DecimalPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="page-header"><div><h1>Payment Status</h1></div></div>

    <div class="panel result">
      <div class="panel-body">
        @if (payment(); as p) {
          @switch (p.status) {
            @case ('Paid') {
              <i class="fa-solid fa-circle-check big ok"></i>
              <h2>Payment successful</h2>
              <p>Your payment has been received. Submit your application to finish.</p>
            }
            @case ('Processing') {
              <i class="fa-solid fa-spinner big wait" [class.fa-spin]="polling()"></i>
              <h2>Waiting for bank confirmation</h2>
              <p>Do not pay again. This page updates when the bank confirms.</p>
            }
            @case ('Failed') {
              <i class="fa-solid fa-circle-xmark big bad"></i>
              <h2>Payment failed</h2>
              <p>{{ p.error || 'The bank did not complete this payment.' }}</p>
              <p class="text-muted">If money was debited, the bank will confirm or return it. You will not be charged twice for this order.</p>
            }
            @case ('Refunded') {
              <i class="fa-solid fa-rotate-left big wait"></i>
              <h2>Payment refunded</h2>
              <p>This payment was returned to its source. Pay again to continue.</p>
            }
            @default {
              <i class="fa-solid fa-circle-exclamation big wait"></i>
              <h2>Payment not completed</h2>
              <p>The bank has not reported a payment for this order. You can go back and try again.</p>
              <p class="text-muted">If money was debited, check the status again in a few minutes.</p>
            }
          }

          <dl>
            <dt>Order number</dt><dd class="mono">{{ p.orderId }}</dd>
            <dt>Amount</dt><dd>₹{{ p.amountPaise / 100 | number: '1.2-2' }}</dd>
            @if (p.paymentId) { <dt>Payment ID</dt><dd class="mono">{{ p.paymentId }}</dd> }
            @if (p.challanNumber) { <dt>Challan No.</dt><dd class="mono">{{ p.challanNumber }}</dd> }
            @if (p.paidAt) { <dt>Paid on</dt><dd>{{ formatDateTime(p.paidAt) }}</dd> }
          </dl>
        } @else if (!error()) {
          <i class="fa-solid fa-spinner fa-spin big wait"></i>
          <h2>Checking your payment</h2>
        }

        @if (error()) {
          <div class="alert alert-error"><i class="fa-solid fa-circle-exclamation"></i> {{ error() }}</div>
        }

        <div class="actions">
          @if (payment()?.status !== 'Paid' && !polling()) {
            <button class="btn btn-secondary" (click)="poll()"><i class="fa-solid fa-rotate"></i> Check status again</button>
          }
          <a class="btn btn-primary" routerLink="/applications/new">
            {{ payment()?.status === 'Paid' ? 'Continue to application' : 'Back to application' }}
          </a>
        </div>
      </div>
    </div>
  `,
  styles: `
    .result { max-width: 560px; margin: 0 auto; text-align: center; }
    .big { font-size: 52px; margin: 12px 0; }
    .ok { color: #2e7d32; } .bad { color: #c62828; } .wait { color: #b26a00; }
    h2 { font-size: 20px; margin: 0 0 6px; }
    dl { display: grid; grid-template-columns: max-content 1fr; gap: 8px 16px; text-align: left; margin: 20px 0; }
    dt { color: var(--text-muted); }
    dd { margin: 0; text-align: right; overflow-wrap: anywhere; }
    .mono { font-family: monospace; }
    .actions { display: flex; justify-content: center; flex-wrap: wrap; gap: 12px; }
  `,
})
export class PaymentResult implements OnInit {
  private readonly payments = inject(PaymentService);
  private readonly destroyRef = inject(DestroyRef);

  /** Bound from the route. */
  readonly id = input.required<string>();

  protected readonly payment = signal<Payment | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly polling = signal(false);
  protected readonly formatDateTime = formatDateTime;

  ngOnInit() {
    this.poll();
  }

  protected poll() {
    this.polling.set(true);
    timer(0, POLL_MS).pipe(
      switchMap((n) => this.payments.status(this.id()).pipe(
        tap((p) => { this.payment.set(p); this.error.set(null); }),
        catchError((err: unknown) => { this.error.set(problemMessage(err)); return of(null); }),
        switchMap((p) => of(this.keepPolling(p, n))),
      )),
      takeWhile((again) => again),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({ complete: () => this.polling.set(false) });
  }

  private keepPolling(p: Payment | null, n: number): boolean {
    if (n + 1 >= MAX_POLLS) return false;
    if (p?.status === 'Processing') return true;
    // Not started or unreachable: a few more looks in case the bank is slow, then let the citizen decide.
    return (p === null || p.status === 'Created') && n < 3;
  }
}

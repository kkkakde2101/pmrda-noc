import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';

export type PaymentStatus = 'Created' | 'Processing' | 'Paid' | 'Failed' | 'Refunded';

export interface Payment {
  id: string;
  status: PaymentStatus;
  amountPaise: number;
  orderId: string | null;
  paymentId: string | null;
  challanNumber: string | null;
  method: string | null;
  paidAt: string | null;
  error: string | null;
}

export interface PaymentConfig {
  configured: boolean;
  amountPaise: number;
}

export interface Checkout {
  url: string;
  fields: Record<string, string>;
}

export interface StartPayment {
  payment: Payment;
  /** Null when the order is already paid or the bank is still processing it. */
  checkout: Checkout | null;
}

export interface StartPaymentInput {
  draftRef: string;
  name: string;
  contact: string;
  email?: string;
}

/** HDFC Collect Now (Razorpay) payments. The server owns the amount, the order and the status. */
@Injectable({ providedIn: 'root' })
export class PaymentService {
  private readonly http = inject(HttpClient);

  config(): Observable<PaymentConfig> {
    return this.http.get<PaymentConfig>('/api/payments/config');
  }

  start(input: StartPaymentInput): Observable<StartPayment> {
    return this.http.post<StartPayment>('/api/payments/orders', input);
  }

  status(id: string): Observable<Payment> {
    return this.http.get<Payment>(`/api/payments/${encodeURIComponent(id)}`);
  }

  /** Leaves the portal: posts the order to the bank's hosted payment page. */
  redirectToCheckout(checkout: Checkout): void {
    const form = document.createElement('form');
    form.method = 'POST';
    form.action = checkout.url;
    for (const [name, value] of Object.entries(checkout.fields)) {
      const input = document.createElement('input');
      input.type = 'hidden';
      input.name = name;
      input.value = value;
      form.appendChild(input);
    }
    document.body.appendChild(form);
    form.submit();
  }
}

# Online payment setup (HDFC Collect Now / Razorpay)

Uses the Orders API and hosted checkout from the HDFC Collect Now integration kit (non-seamless, full-page redirect).

## 1. Database

Run `PMRDA_NOC_Database.sql` again. It is safe to repeat and adds `PaymentOrders`, `PaymentAttempts` and `PaymentLogs`.

## 2. Keys

Never commit the secrets. For development:

```
cd api/src/PMRDA.Api
dotnet user-secrets set "Razorpay:KeyId" "rzp_test_..."
dotnet user-secrets set "Razorpay:KeySecret" "..."
dotnet user-secrets set "Razorpay:WebhookSecret" "..."
dotnet user-secrets set "Razorpay:PublicBaseUrl" "http://localhost:4200"
```

Then start the API with `ASPNETCORE_ENVIRONMENT=Development dotnet run --urls http://localhost:5050` and the site with `npm start` in `web`.

On the server, use environment variables (`Razorpay__KeyId`, `Razorpay__KeySecret`, ...) or `appsettings.Production.json`, which git ignores.
`PublicBaseUrl` is the HTTPS address citizens use: `https://elfms.pmrda.gov.in/smartcity/tree-noc`.
Build the site for that path with `npx ng build --base-href /smartcity/tree-noc/`, and host the API as the IIS application at the same path. The fee is `Razorpay:FeeInPaise` (200000 = ₹2,000).

## 3. Webhook

In the Razorpay dashboard, go to Settings > Webhooks and add:

- URL: `https://elfms.pmrda.gov.in/smartcity/tree-noc/api/payments/webhook`
- Secret: the same value as `Razorpay:WebhookSecret`
- Events: `payment.authorized`, `payment.captured`, `payment.failed`, `order.paid`, `refund.processed`

The webhook is what settles a payment the bank confirms late, after the citizen has closed the page.

## 4. Security audit checklist

| Bank's question | Answer |
|---|---|
| Transactions stored, including failed | `PaymentOrders`, `PaymentAttempts` |
| Confirmation based on database status | Yes, the status page reads the stored status |
| Dual inquiry (Status API) | `GET /v1/orders/{id}/payments` after every callback and webhook |
| Verification request and response logs | `PaymentLogs` |
| Response page shows order number, amount, message | `/payment/{reference}` |
| Response URL | `https://elfms.pmrda.gov.in/smartcity/tree-noc/api/payments/callback/{reference}` |
| Integration type | Non-seamless |
| WebView flags | Not applicable: this is a website, not an app WebView |

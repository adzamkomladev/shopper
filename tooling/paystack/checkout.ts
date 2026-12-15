import type { ServerResponse } from "node:http";

type Reply = (response: ServerResponse, status: number, body: unknown) => void;

/** Paystack's hosted checkout: `/transaction/initialize` answers a payment page for the reference. */
export function paystackCheckout(reply: Reply, portal: string, sign: (body: string) => string) {
  const payments = new Map<string, { amount: number; callback: string }>();
  return {
    origin: "https://checkout.paystack.test",
    async pay(method: string | undefined, reference: string, response: ServerResponse) {
      const payment = payments.get(reference);
      if (!payment) return reply(response, 404, {});
      if (method === "GET") {
        response.writeHead(200, { "content-type": "text/html" });
        return response.end(
          '<form method="post"><button>Pay now</button></form><link rel="icon" href="data:,">',
        );
      }
      const body = JSON.stringify({
        event: "charge.success",
        data: { status: "success", reference, amount: payment.amount },
      });
      const result = await fetch(`${portal}/api/webhooks/paystack`, {
        method: "POST",
        body,
        headers: { "content-type": "application/json", "x-paystack-signature": sign(body) },
      });
      if (!result.ok) return reply(response, 502, { error: await result.text() });
      response.writeHead(303, { location: payment.callback });
      response.end();
    },
    /** Answers `/transaction/initialize`; false when the request is not one. */
    handle(method: string, path: string, body: unknown, response: ServerResponse) {
      if (method !== "POST" || path !== "/transaction/initialize") return false;
      const input = body as {
        reference?: string;
        amount?: number;
        currency?: string;
        email?: string;
        callback_url?: string;
      };
      if (
        !input.reference ||
        !Number.isSafeInteger(input.amount) ||
        input.currency !== "GHS" ||
        !input.email
      )
        reply(response, 400, { status: false, message: "Invalid checkout request" });
      else {
        if (portal && input.callback_url)
          payments.set(input.reference, { amount: input.amount!, callback: input.callback_url });
        reply(response, 200, {
          status: true,
          message: "Authorization URL created",
          data: {
            authorization_url: `${this.origin}/${input.reference}`,
            access_code: `access-${input.reference}`,
            reference: input.reference,
          },
        });
      }
      return true;
    },
  };
}

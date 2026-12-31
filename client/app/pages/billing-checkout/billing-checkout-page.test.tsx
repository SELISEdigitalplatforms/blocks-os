import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  navigateTo: vi.fn(),
  billingBase: "https://billing.example.test/",
}));

vi.mock("@/lib/runtime-env", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/lib/runtime-env")>();
  return {
    ...actual,
    getRuntimeEnv: (key: Parameters<typeof actual.getRuntimeEnv>[0]) =>
      key === "BLOCKS_BILLING_BASE_URL" ? h.billingBase : actual.getRuntimeEnv(key),
  };
});
vi.mock("./checkout-key", async (importOriginal) => ({
  ...(await importOriginal<typeof import("./checkout-key")>()),
  navigateTo: h.navigateTo,
}));

import { BillingCheckoutPage } from "./billing-checkout-page";
import { keyFromHash, recalledCheckoutKey, rememberCheckoutKey } from "./checkout-key";

const SESSION_URL = "https://billing.example.test/checkout/v1/sessions/chk_1";
const BACK = "https://os.example.test/app/project/grp-1/subscription-usage";

const view = (overrides: Record<string, unknown> = {}) => ({
  id: "chk_1",
  status: "CREATED",
  kind: "CHANGE_PLAN",
  expiresAt: "2026-12-14T10:00:00Z",
  subject: { name: "Proj" },
  plan: { code: "pro", name: "Pro", option: "monthly", optionName: "Monthly" },
  quote: {
    quoteId: "q_1",
    lines: [{ description: "Pro (prorated)", amount: 2900 }],
    subtotal: 2900,
    discount: 0,
    tax: 0,
    total: 2900,
    amountDueNow: 2900,
    currency: "CHF",
    nextCharge: null,
  },
  payment: { state: "NONE", redirectUrl: null },
  lastPaymentFailure: null,
  successUrl: BACK,
  cancelUrl: BACK,
  ...overrides,
});

const json = (status: number, body: unknown) =>
  Promise.resolve(
    new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } }),
  );

const fetchMock = vi.fn();

const renderPage = (hash = "") => {
  window.history.replaceState(null, "", `/billing/checkout/chk_1${hash}`);
  return render(
    <MemoryRouter initialEntries={["/billing/checkout/chk_1"]}>
      <Routes>
        <Route path="/billing/checkout/:id" element={<BillingCheckoutPage />} />
      </Routes>
    </MemoryRouter>,
    { wrapper: createWrapper() },
  );
};

describe("BillingCheckoutPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.billingBase = "https://billing.example.test/";
    sessionStorage.clear();
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("reads the session with the key from the fragment, keeps the key and shows the plan and amount due", async () => {
    fetchMock.mockImplementation(() => json(200, view()));

    renderPage("#k=secret-key");

    expect(await screen.findByTestId("checkout-due-now")).toHaveTextContent("CHF");
    expect(screen.getByTestId("checkout-due-now")).toHaveTextContent("29.00");
    expect(screen.getByTestId("checkout-plan")).toHaveTextContent("Pro (Monthly)");
    expect(screen.getByText("Proj")).toBeTruthy();
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe(SESSION_URL);
    expect((init.headers as Record<string, string>)["Checkout-Key"]).toBe("secret-key");
    expect(init.credentials).toBe("omit");
    expect(recalledCheckoutKey("chk_1")).toBe("secret-key");
    expect(window.location.hash).toBe("");
  });

  it("confirms with a fresh idempotency key and follows the payment redirect", async () => {
    const user = userEvent.setup();
    fetchMock.mockImplementation((url: string) =>
      url.endsWith("/confirm")
        ? json(
            200,
            view({
              status: "AWAITING_PAYMENT",
              payment: {
                state: "REDIRECT",
                redirectUrl: "https://billing.example.test/test-gateway/pay/tx_1",
              },
            }),
          )
        : json(200, view()),
    );

    renderPage("#k=secret-key");
    await user.click(await screen.findByRole("button", { name: /Pay/ }));

    await waitFor(() =>
      expect(h.navigateTo).toHaveBeenCalledWith(
        "https://billing.example.test/test-gateway/pay/tx_1",
      ),
    );
    const confirmCall = fetchMock.mock.calls.find(([url]) => (url as string).endsWith("/confirm"))!;
    const headers = confirmCall[1].headers as Record<string, string>;
    expect(confirmCall[0]).toBe(`${SESSION_URL}/confirm`);
    expect(confirmCall[1].method).toBe("POST");
    expect(headers["Checkout-Key"]).toBe("secret-key");
    expect(headers["Idempotency-Key"]).toBeTruthy();
    expect(JSON.parse(confirmCall[1].body as string)).toEqual({ quoteId: "q_1" });
  });

  it("on return without the fragment uses the kept key and shows the success with the way back", async () => {
    rememberCheckoutKey("chk_1", "kept-key");
    fetchMock.mockImplementation(() =>
      json(200, view({ status: "COMPLETED", payment: { state: "SUCCEEDED" } })),
    );

    renderPage();

    expect(await screen.findByText("Plan changed")).toBeTruthy();
    expect(screen.getByText("Payment received. The plan is now Pro.")).toBeTruthy();
    expect(screen.getByRole("link", { name: "Back to Subscription & usage" })).toHaveAttribute(
      "href",
      BACK,
    );
    expect((fetchMock.mock.calls[0][1].headers as Record<string, string>)["Checkout-Key"]).toBe(
      "kept-key",
    );
    await waitFor(() => expect(recalledCheckoutKey("chk_1")).toBeNull());
  });

  it("shows a payment in progress while billing settles it", async () => {
    rememberCheckoutKey("chk_1", "kept-key");
    fetchMock.mockImplementation(() =>
      json(200, view({ status: "AWAITING_PAYMENT", payment: { state: "PROCESSING" } })),
    );

    renderPage();

    expect(await screen.findByText("Payment in progress")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Pay/ })).toBeNull();
  });

  it.each([
    ["EXPIRED", /has expired/],
    ["CANCELLED", /was cancelled/],
  ])("says a %s checkout is closed and links back", async (status, message) => {
    rememberCheckoutKey("chk_1", "kept-key");
    fetchMock.mockImplementation(() => json(200, view({ status })));

    renderPage();

    expect(await screen.findByText(message)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Back to Subscription & usage" })).toHaveAttribute(
      "href",
      BACK,
    );
    expect(screen.queryByRole("button", { name: /Pay/ })).toBeNull();
  });

  it("shows a refusal of the confirm", async () => {
    const user = userEvent.setup();
    fetchMock.mockImplementation((url: string) =>
      url.endsWith("/confirm")
        ? json(409, { code: "quote_changed", detail: "The quote changed." })
        : json(200, view()),
    );

    renderPage("#k=secret-key");
    await user.click(await screen.findByRole("button", { name: /Pay/ }));

    expect(await screen.findByText(/The price has changed/)).toBeTruthy();
    expect(h.navigateTo).not.toHaveBeenCalled();
  });

  it("says the link is not valid when billing answers 404", async () => {
    fetchMock.mockImplementation(() => json(404, { code: "not_found", detail: "Not found." }));

    renderPage("#k=wrong");

    expect(
      await screen.findByText("This checkout does not exist or the link is not valid."),
    ).toBeTruthy();
  });

  it("asks to start again when there is no key", async () => {
    renderPage();

    expect(await screen.findByText(/link is incomplete/)).toBeTruthy();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("says checkout is not configured without billing's URL", async () => {
    h.billingBase = "";

    renderPage("#k=secret-key");

    expect(await screen.findByText("Checkout is not configured on this platform.")).toBeTruthy();
    expect(fetchMock).not.toHaveBeenCalled();
  });
});

describe("keyFromHash", () => {
  it("reads k from the fragment", () => {
    expect(keyFromHash("#k=abc")).toBe("abc");
    expect(keyFromHash("#x=1&k=abc")).toBe("abc");
    expect(keyFromHash("")).toBeNull();
    expect(keyFromHash("#k=")).toBeNull();
  });
});

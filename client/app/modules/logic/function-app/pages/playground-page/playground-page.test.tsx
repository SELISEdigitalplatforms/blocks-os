import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const playground = vi.hoisted(() => ({
  send: vi.fn(),
  getSaved: vi.fn(),
  sendAction: vi.fn(),
  runSchedule: vi.fn(),
  createRequest: vi.fn(),
  updateRequest: vi.fn(),
  createFolder: vi.fn(),
  deleteFolder: vi.fn(),
  deleteRequest: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));
// Workspace diffs come from the source control service; the same mock answers them.
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({
  get scmService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/playground.service", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/modules/logic/function-app/services/playground.service")>();
  return { ...actual, playgroundService: playground };
});
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os")>();
  return { ...actual, useProjectStore: () => ({ selectedProject: { tenantId: "TENANT1", environment: "dev" } }) };
});

// The page mounts once the project and the user are known.
vi.mock("@seliseblocks/genesis-os/store", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/store")>();
  const user = { sub: "user-1" };
  return { ...actual, useAuthStore: (select: (state: { user: typeof user }) => unknown) => select({ user }) };
});

import { PlaygroundPage } from "@/modules/logic/function-app/pages/playground-page/playground-page";

const SECRET = "secret-token-xyz";
const CREATE_ORDER = /create-order/;
const SEND = "Send";
const ORDER_PATH = "/orders/:id";
const SEND_ANYWAY = "Send anyway";
const BEARER_TOKEN = "Signed-in user";
const files = [
  { path: "functions/create-order.ts", content: "x" },
  { path: ".blocks/functions/create-order.json", content: JSON.stringify({ routes: [{ method: "POST", path: "/orders" }] }) },
  { path: "functions/get-order.ts", content: "x" },
  { path: ".blocks/functions/get-order.json", content: JSON.stringify({ routes: [{ method: "GET", path: ORDER_PATH }] }) },
];

const answer = (status = 201) => ({
  status,
  statusText: status === 201 ? "Created" : "OK",
  durationMs: 38,
  bytes: 13,
  body: '{"id":"6750"}',
  headers: { "content-type": "application/json" },
  requestId: "r1",
  coldStart: false,
  streamed: false,
});

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <PlaygroundPage />
    </MemoryRouter>,
  );

const openFunction = async (name: RegExp, path: string) => {
  fireEvent.click(await screen.findByRole("button", { name }));
  const list = screen.getByRole("complementary", { name: "Requests" });
  fireEvent.click(within(list).getByRole("button", { name: (accessibleName) => accessibleName.endsWith(path) }));
};

describe("PlaygroundPage", () => {
  beforeEach(() => {
    globalThis.localStorage.clear();
    globalThis.sessionStorage.clear();
    Object.values(playground).forEach((fn) => fn.mockReset());
    playground.getSaved.mockResolvedValue({ folders: [], requests: [] });
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getDiff.mockImplementation(({ to }: { to?: string | null }) =>
      Promise.resolve(to ? files.map((file) => ({ path: file.path, status: "added", oldContent: null, newContent: file.content })) : []),
    );
    service.current.getRunTail.mockResolvedValue({ requestId: "r1", run: null, lines: [], next: 0 });
  });

  it("asks before a call that can change data, then sends it with the project key path", async () => {
    playground.send.mockResolvedValue(answer());
    renderPage();
    await openFunction(CREATE_ORDER, "/orders");
    fireEvent.click(screen.getByRole("button", { name: SEND }));

    expect(await screen.findByText("This calls the live version and can change data")).toBeVisible();
    expect(playground.send).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: SEND_ANYWAY }));

    await waitFor(() => expect(playground.send).toHaveBeenCalledWith(expect.objectContaining({ method: "POST", path: "/orders" }), "TENANT1", expect.anything()));
    expect(await screen.findByText("201 Created")).toBeVisible();
  });

  it("'Do not ask again' is remembered for the session; a GET never asks", async () => {
    playground.send.mockResolvedValue(answer(200));
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.click(screen.getByRole("button", { name: SEND }));
    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(1));

    await openFunction(CREATE_ORDER, "/orders");
    fireEvent.click(screen.getByRole("button", { name: SEND }));
    fireEvent.click(await screen.findByLabelText("Do not ask again in this session"));
    fireEvent.click(screen.getByRole("button", { name: SEND_ANYWAY }));
    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(2));
    fireEvent.click(screen.getByRole("button", { name: SEND }));
    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(3));
    expect(screen.queryByText(SEND_ANYWAY)).not.toBeInTheDocument();
  });

  it("each opened request gets its own tab, and closing one shows the next", async () => {
    renderPage();
    await openFunction(CREATE_ORDER, "/orders");
    await openFunction(/get-order/, ORDER_PATH);
    const tabs = screen.getByRole("tablist", { name: "Open requests" });
    // The empty start tab plus the two requests.
    expect(within(tabs).getAllByRole("tab")).toHaveLength(3);
    expect(screen.getByLabelText("Value of :id")).toBeVisible();

    fireEvent.click(within(tabs).getByRole("button", { name: `Close ${ORDER_PATH}` }));
    expect(within(tabs).getAllByRole("tab")).toHaveLength(2);
    expect(screen.queryByLabelText("Value of :id")).not.toBeInTheDocument();
  });

  it("a Bearer token is sent but never kept in history or storage", async () => {
    playground.send.mockResolvedValue(answer(200));
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Auth" }));
    fireEvent.click(await screen.findByText(BEARER_TOKEN));
    fireEvent.change(screen.getByLabelText("Token"), { target: { value: SECRET } });
    fireEvent.click(screen.getByRole("button", { name: SEND }));

    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(1));
    expect(playground.send.mock.calls[0][0].headers.Authorization).toBe(`Bearer ${SECRET}`);
    await waitFor(() => expect(globalThis.localStorage.length).toBeGreaterThan(0));
    expect(JSON.stringify({ ...globalThis.localStorage, ...globalThis.sessionStorage })).not.toContain(SECRET);
  });

  it("a header row named x-blocks-key is refused; calls always carry the project key", async () => {
    playground.send.mockResolvedValue(answer(200));
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Headers" }));
    const table = await screen.findByRole("table", { name: "Headers" });
    fireEvent.change(within(table).getAllByLabelText("Name").at(-1)!, { target: { value: "X-Blocks-Key" } });
    expect(await screen.findByRole("alert")).toHaveTextContent("always the selected project's key");
    expect(within(table).getAllByLabelText("Name").map((input) => (input as HTMLInputElement).value)).not.toContain("X-Blocks-Key");
    fireEvent.click(screen.getByRole("button", { name: SEND }));

    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(1));
    expect(playground.send.mock.calls[0][1]).toBe("TENANT1");
  });

  it("a call that gets no answer says so and offers Try again", async () => {
    const { PlaygroundCallFailed } = await import("@/modules/logic/function-app/services/playground.service");
    playground.send.mockRejectedValue(new PlaygroundCallFailed("network"));
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.click(screen.getByRole("button", { name: SEND }));
    expect(await screen.findByText("Call failed")).toBeVisible();
    expect(screen.getByText("Nothing ran, so no data changed.")).toBeVisible();
  });

  it("Copy as curl never puts the token in the clipboard", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(globalThis.navigator, "clipboard", { value: { writeText }, configurable: true });
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Auth" }));
    fireEvent.click(await screen.findByText(BEARER_TOKEN));
    fireEvent.change(screen.getByLabelText("Token"), { target: { value: SECRET } });
    fireEvent.click(screen.getByRole("button", { name: "Copy as curl (no token)" }));

    await waitFor(() => expect(writeText).toHaveBeenCalledTimes(1));
    expect(writeText.mock.calls[0][0]).toMatch(/^curl -X GET /);
    expect(writeText.mock.calls[0][0]).not.toContain(SECRET);
  });

  it("Import from curl says what is wrong, then opens the request in a new tab without the sign-in parts", async () => {
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Import from curl" }));
    const box = screen.getByLabelText("Import from curl", { selector: "textarea" });
    fireEvent.change(box, { target: { value: "wget https://example.test/a" } });
    fireEvent.click(screen.getByRole("button", { name: "Import" }));
    expect(await screen.findByText("The command must start with curl.")).toBeVisible();

    const tabCount = () => within(screen.getByRole("tablist", { name: "Open requests", hidden: true })).getAllByRole("tab", { hidden: true }).length;
    const before = tabCount();
    fireEvent.change(box, { target: { value: `curl -X POST https://example.test/api/fn/orders -H 'Authorization: Bearer ${SECRET}' -H 'x-tag: pg' -d '{"a":1}'` } });
    fireEvent.click(screen.getByRole("button", { name: "Import" }));

    await waitFor(() => expect(tabCount()).toBe(before + 1));
    expect(screen.getByLabelText("Address")).toHaveValue("/orders");
    expect(JSON.stringify({ ...globalThis.localStorage, ...globalThis.sessionStorage })).not.toContain(SECRET);
  });

  it("Save stores only the request: no tests, settings, token or answer", async () => {
    playground.send.mockResolvedValue(answer(200));
    playground.createRequest.mockResolvedValue({ id: "s1", version: 1 });
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Auth" }));
    fireEvent.click(await screen.findByText(BEARER_TOKEN));
    fireEvent.change(screen.getByLabelText("Token"), { target: { value: SECRET } });
    fireEvent.click(screen.getByRole("button", { name: SEND }));
    await waitFor(() => expect(playground.send).toHaveBeenCalledTimes(1));

    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    expect(screen.queryByText(/as an example/)).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Request name"), { target: { value: "One order" } });
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Save" }));

    await waitFor(() => expect(playground.createRequest).toHaveBeenCalledTimes(1));
    const saved = playground.createRequest.mock.calls[0][0];
    expect(saved).not.toHaveProperty("tests");
    expect(saved).not.toHaveProperty("settings");
    expect(saved).not.toHaveProperty("examples");
    expect(JSON.stringify(saved)).not.toContain(SECRET);
  });

  it("the Auth tab offers only No sign-in and Signed-in user (no cookie sign-in), signed-in first by default", async () => {
    renderPage();
    await openFunction(/get-order/, ORDER_PATH);
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Auth" }));
    const group = await screen.findByRole("radiogroup", { name: "Auth" });
    expect(within(group).getAllByRole("radio")).toHaveLength(2);
    expect(within(group).getByRole("radio", { name: /Signed-in user/ })).toBeChecked();
    expect(screen.queryByText("Signed in as me")).not.toBeInTheDocument();
  });

  it("nothing deployed: points to Deploy instead of the client", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: null }));
    renderPage();
    expect(await screen.findByText("Nothing deployed yet")).toBeVisible();
    expect(screen.getByRole("link", { name: "Go to Deploy" })).toBeVisible();
  });

  describe("while the functions wake up (503 FN_WAKING)", () => {
    const waking = (retryAfter?: string) => ({
      ...answer(503),
      status: 503,
      statusText: "Service Unavailable",
      body: '{"code":"FN_WAKING","message":"waking"}',
      headers: retryAfter ? { "retry-after": retryAfter } : {},
    });
    const sendGet = async () => {
      renderPage();
      await openFunction(/get-order/, ORDER_PATH);
      fireEvent.click(screen.getByRole("button", { name: SEND }));
    };

    beforeEach(() => vi.useFakeTimers({ shouldAdvanceTime: true }));
    afterEach(() => vi.useRealTimers());

    it("waits Retry-After and sends the same call again, then shows the final answer", async () => {
      playground.send.mockResolvedValueOnce(waking("7")).mockResolvedValue(answer(200));
      await sendGet();
      expect(await screen.findByText(/Waking up your functions/)).toBeVisible();
      expect(screen.getByText(/Your call is sent again when they are up/)).toBeVisible();
      expect(playground.send).toHaveBeenCalledTimes(1);

      await vi.advanceTimersByTimeAsync(6_000);
      expect(playground.send).toHaveBeenCalledTimes(1);
      await vi.advanceTimersByTimeAsync(1_500);
      expect(playground.send).toHaveBeenCalledTimes(2);
      expect(playground.send.mock.calls[1][0]).toEqual(playground.send.mock.calls[0][0]);
      expect(await screen.findByText("200 OK")).toBeVisible();
    });

    it("Stop ends the waiting and sends nothing more", async () => {
      playground.send.mockResolvedValue(waking());
      await sendGet();
      await screen.findByText(/Waking up your functions/);
      fireEvent.click(screen.getAllByRole("button", { name: "Stop" })[0]);
      expect(await screen.findByText("You stopped the call before the answer came.")).toBeVisible();
      await vi.advanceTimersByTimeAsync(60_000);
      expect(playground.send).toHaveBeenCalledTimes(1);
    });

    it("gives up after the wake budget with a clear failure and Try again", async () => {
      playground.send.mockResolvedValue(waking("30"));
      await sendGet();
      await screen.findByText(/Waking up your functions/);
      await vi.advanceTimersByTimeAsync(125_000);
      expect(await screen.findByText("Your functions did not start in time.")).toBeVisible();
      expect(screen.getByRole("button", { name: "Try again" })).toBeVisible();
      const sent = playground.send.mock.calls.length;
      await vi.advanceTimersByTimeAsync(60_000);
      expect(playground.send).toHaveBeenCalledTimes(sent);
    });

    it("any other 503 is a normal result and is not sent again", async () => {
      playground.send.mockResolvedValue({ ...waking("1"), body: '{"code":"FN_BUSY"}' });
      await sendGet();
      expect(await screen.findByText("503 Service Unavailable")).toBeVisible();
      await vi.advanceTimersByTimeAsync(10_000);
      expect(playground.send).toHaveBeenCalledTimes(1);
    });

    it("no call time limit: a very long wait is never turned into a time-out", async () => {
      let answerCall: (value: ReturnType<typeof answer>) => void = () => undefined;
      playground.send.mockReturnValue(new Promise((resolve) => (answerCall = resolve)));
      await sendGet();
      await vi.advanceTimersByTimeAsync(600_000);
      expect(screen.queryByText("Call failed")).not.toBeInTheDocument();
      answerCall(answer(200));
      expect(await screen.findByText("200 OK")).toBeVisible();
    });
  });
});

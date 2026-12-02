import { beforeEach, describe, expect, it, vi } from "vitest";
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
  addExample: vi.fn(),
  createFolder: vi.fn(),
  deleteFolder: vi.fn(),
  deleteRequest: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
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

import { PlaygroundPage } from "@/modules/logic/function-app/pages/playground-page/playground-page";

const SECRET = "secret-token-xyz";
const CREATE_ORDER = /create-order/;
const SEND = "Send";
const ORDER_PATH = "/orders/:id";
const SEND_ANYWAY = "Send anyway";
const slash = String.raw`\/`;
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
  fireEvent.click(within(list).getByRole("button", { name: new RegExp(path.replaceAll("/", slash) + "$") }));
};

describe("PlaygroundPage", () => {
  beforeEach(() => {
    globalThis.localStorage.clear();
    globalThis.sessionStorage.clear();
    Object.values(playground).forEach((fn) => fn.mockReset());
    playground.getSaved.mockResolvedValue({ folders: [], requests: [] });
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getDiff.mockImplementation((_from?: string | null, to?: string | null) =>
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
    fireEvent.click(await screen.findByText("Bearer token"));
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

  it("nothing deployed: points to Deploy instead of the client", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: null }));
    renderPage();
    expect(await screen.findByText("Nothing deployed yet")).toBeVisible();
    expect(screen.getByRole("link", { name: "Go to Deploy" })).toBeVisible();
  });
});

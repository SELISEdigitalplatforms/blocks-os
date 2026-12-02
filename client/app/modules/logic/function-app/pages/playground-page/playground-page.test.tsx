import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os")>();
  return { ...actual, useProjectStore: () => ({ selectedProject: { tenantId: "TENANT1", environment: "dev" } }) };
});

import { PlaygroundPage } from "@/modules/logic/function-app/pages/playground-page/playground-page";
import { parseHeaderLines } from "@/modules/logic/function-app/utils/playground";

const files = [
  { path: "functions/create-order.ts", content: "x" },
  { path: ".blocks/functions/create-order.json", content: JSON.stringify({ routes: [{ method: "POST", path: "/orders" }] }) },
  { path: "functions/nightly.ts", content: "y" },
  { path: ".blocks/functions/nightly.json", content: JSON.stringify({ triggers: ["schedule"] }) },
];

describe("PlaygroundPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "a41f9c2bbb" }));
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ files: files.map((file) => ({ path: file.path, hash: file.path, size: 1, status: "unchanged" as const })) }),
    );
    service.current.getDiff.mockImplementation((_from?: string | null, to?: string | null) =>
      Promise.resolve(to ? files.map((file) => ({ path: file.path, status: "added", oldContent: null, newContent: file.content })) : []),
    );
    service.current.getRunTail.mockResolvedValue({ requestId: "r1", run: null, lines: [], next: 0 });
  });

  it("calls the function's route with the tenant key and shows what came back", async () => {
    service.current.callFunction.mockResolvedValue({
      status: 201,
      statusText: "Created",
      durationMs: 38,
      bytes: 32,
      body: '{"id":"6750"}',
      headers: { "x-request-id": "r1" },
      requestId: "r1",
    });
    renderWithProviders(
      <MemoryRouter>
        <PlaygroundPage />
      </MemoryRouter>,
    );
    fireEvent.click(await screen.findByRole("button", { name: /create-order/ }));
    fireEvent.click(screen.getByRole("button", { name: "Send" }));

    await waitFor(() =>
      expect(service.current.callFunction).toHaveBeenCalledWith(expect.objectContaining({ method: "POST", path: "/orders", tenantKey: "TENANT1" })),
    );
    expect(await screen.findByText("201 Created")).toBeVisible();
    // The call is kept in My recent calls.
    expect(screen.getAllByRole("button", { name: /create-order/ })).toHaveLength(2);
  });

  it("Run again sends the saved call once more, and no token is kept in the browser", async () => {
    globalThis.localStorage.clear();
    service.current.callFunction.mockResolvedValue({ status: 200, statusText: "OK", durationMs: 5, bytes: 2, body: "{}", headers: {}, requestId: "r1" });
    renderWithProviders(
      <MemoryRouter>
        <PlaygroundPage />
      </MemoryRouter>,
    );
    fireEvent.click(await screen.findByRole("button", { name: /create-order/ }));
    fireEvent.mouseDown(screen.getByRole("tab", { name: "Call as" }));
    fireEvent.change(screen.getByLabelText(/Authorization header/), { target: { value: "Bearer secret-token" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(service.current.callFunction).toHaveBeenCalledTimes(1));

    fireEvent.click(await screen.findByRole("button", { name: "Run again" }));
    await waitFor(() => expect(service.current.callFunction).toHaveBeenCalledTimes(2));
    expect(service.current.callFunction).toHaveBeenLastCalledWith(expect.objectContaining({ method: "POST", path: "/orders", headers: {} }));
    expect(JSON.stringify(globalThis.localStorage)).not.toContain("secret-token");
  });

  it("a schedule-only function cannot be called over HTTP", async () => {
    renderWithProviders(
      <MemoryRouter>
        <PlaygroundPage />
      </MemoryRouter>,
    );
    expect(await screen.findByRole("button", { name: /nightly/ })).toBeDisabled();
  });
});

describe("headers text", () => {
  it("reads key: value lines and ignores the rest", () => {
    expect(parseHeaderLines("x-a: 1\nbroken\n : nope\nAuthorization: Bearer a:b")).toEqual({ "x-a": "1", Authorization: "Bearer a:b" });
  });
});

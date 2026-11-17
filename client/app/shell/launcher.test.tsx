import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider, useLocation } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  selected: null as { itemId: string; tenantGroupId: string } | null,
  env: {} as Record<string, string>,
  toast: vi.fn(),
}));

vi.mock("@/hooks/use-toast", () => ({ showErrorToast: h.toast }));
vi.mock("@/lib/runtime-env", () => ({ getRuntimeEnv: (key: string) => h.env[key] ?? "" }));
vi.mock("@seliseblocks/genesis-os/store", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/store")>();
  return { ...actual, useProjectStore: () => ({ selectedProject: h.selected }) };
});
vi.mock("@seliseblocks/genesis-os/i18n", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@seliseblocks/genesis-os/i18n")>();
  return {
    ...actual,
    useT: () => ({ t: (key: string) => key.split(".").pop() }),
    tStatic: (_module: string, key: string) => key.split(".").pop(),
  };
});

import { areaHomePath, buildInitiateUrl, LAUNCHER_APPS } from "./launcher";
import { AppLauncher } from "./app-launcher";

describe("launcher model", () => {
  it("has the five area tiles and the four external ones", () => {
    const by = (kind: string) => LAUNCHER_APPS.filter((app) => app.kind === kind).map((app) => app.key);
    expect(by("area").sort()).toEqual(["data", "localization", "logic", "monitor", "os"]);
    expect(by("external").sort()).toEqual(["agents", "iam", "release", "utilities"]);
  });

  it("areaHomePath goes to the area home in the environment, or to the project list with none", () => {
    expect(areaHomePath("data", "env-1")).toBe("/app/env-1/data-gateway");
    expect(areaHomePath("os", "env-1")).toBe("/app/env-1/dashboard");
    expect(areaHomePath("localization", "env-1")).toBe("/app/env-1/services/language");
    expect(areaHomePath("monitor", "env-1")).toBe("/app/env-1/monitor/monitor");
    expect(areaHomePath("logic", "env-1")).toBe("/app/env-1/workflow");
    for (const area of ["os", "data", "logic", "localization", "monitor"] as const) {
      expect(areaHomePath(area, null)).toBe("/app/console");
      expect(areaHomePath(area, undefined)).toBe("/app/console");
    }
  });

  it("buildInitiateUrl carries the app's own client id and callback", () => {
    const url = buildInitiateUrl("https://iam.test", "KEY", "client-9", "https://app.test/login/callback");
    const parsed = new URL(url);
    expect(parsed.origin + parsed.pathname).toBe("https://iam.test/api/idp/initiate");
    expect(parsed.searchParams.get("clientId")).toBe("client-9");
    expect(parsed.searchParams.get("redirectUri")).toBe("https://app.test/login/callback");
    expect(parsed.searchParams.get("x-blocks-key")).toBe("KEY");
  });
});

function Where() {
  const { pathname } = useLocation();
  return <div data-testid="where">{pathname}</div>;
}

function renderLauncher(url = "/app/console") {
  const navigateExternal = vi.fn();
  const layout = (
    <>
      <AppLauncher navigateExternal={navigateExternal} />
      <Where />
    </>
  );
  const router = createMemoryRouter(
    [
      { path: "/app/console", element: layout },
      { path: "/app/:itemId", element: layout },
      { path: "*", element: layout },
    ],
    { initialEntries: [url] },
  );
  render(<RouterProvider router={router} />);
  return { navigateExternal };
}

const openAndClick = async (name: RegExp) => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("button", { name: /SELISE_BLOCKS_APPS/i }));
  await user.click(await screen.findByRole("button", { name }));
};

describe("AppLauncher", () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    h.toast.mockReset();
    h.selected = null;
    h.env = {
      BLOCKS_X_BLOCKS_KEY: "KEY",
      BLOCKS_IAM_BASE_URL: "https://iam.test",
      BLOCKS_IAM_CLIENT_ID: "iam-client",
      BLOCKS_IAM_CALLBACK_URL: "https://iam.test/cb",
      BLOCKS_RELEASE_CLIENT_ID: "release-client",
      BLOCKS_RELEASE_CALLBACK_URL: "https://release.test/cb",
    };
    vi.stubGlobal("fetch", fetchMock);
    localStorage.clear();
  });

  it("an area tile navigates in-app with no IAM call (project selected)", async () => {
    h.selected = { itemId: "env-1", tenantGroupId: "tg-1" };
    renderLauncher("/app/console");
    await openAndClick(/^data$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-1/data-gateway");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("with nothing selected an area tile goes to the project list", async () => {
    renderLauncher("/app/project/tg-1/settings");
    await openAndClick(/^monitor$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/console");
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("an external tile calls /api/idp/initiate with its own client id and callback, then leaves", async () => {
    fetchMock.mockResolvedValue({ json: async () => ({ redirect_uri: "https://release.test/authorize?x=1" }) });
    const { navigateExternal } = renderLauncher("/app/console");
    await openAndClick(/^release$/i);
    await waitFor(() => expect(navigateExternal).toHaveBeenCalledWith("https://release.test/authorize?x=1"));
    const [calledUrl, init] = fetchMock.mock.calls[0];
    const parsed = new URL(calledUrl as string);
    expect(parsed.origin + parsed.pathname).toBe("https://iam.test/api/idp/initiate");
    expect(parsed.searchParams.get("clientId")).toBe("release-client");
    expect(parsed.searchParams.get("redirectUri")).toBe("https://release.test/cb");
    expect((init as { headers: Record<string, string> }).headers["X-Blocks-Key"]).toBe("KEY");
  });

  it("shows an error and stays when IAM gives no redirect", async () => {
    fetchMock.mockResolvedValue({ json: async () => ({}) });
    const { navigateExternal } = renderLauncher("/app/console");
    await openAndClick(/^iam$/i);
    await waitFor(() => expect(h.toast).toHaveBeenCalled());
    expect(navigateExternal).not.toHaveBeenCalled();
  });

  it("refuses a non-http redirect from IAM", async () => {
    fetchMock.mockResolvedValue({ json: async () => ({ redirect_uri: "javascript:alert(1)" }) });
    const { navigateExternal } = renderLauncher("/app/console");
    await openAndClick(/^iam$/i);
    await waitFor(() => expect(h.toast).toHaveBeenCalled());
    expect(navigateExternal).not.toHaveBeenCalled();
  });

  it("takes the environment from the URL when the store has none", async () => {
    renderLauncher("/app/env-7");
    await openAndClick(/^logic$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-7/workflow");
  });
});

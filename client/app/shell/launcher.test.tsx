import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider, useLocation } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  selected: null as { itemId: string; tenantGroupId: string } | null,
}));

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

import { consumeDeepLink } from "@/lib/deep-link";
import { AppLauncher } from "./app-launcher";
import { areaHomePath, areaHomeRelative, LAUNCHER_APPS } from "./launcher";
import { resolveOldConsoleUrl } from "./go-route";

describe("launcher model", () => {
  it("has the five area tiles only (the external apps live in genesis's own switcher)", () => {
    expect(LAUNCHER_APPS.map((app) => app.key).sort()).toEqual(["data", "localization", "logic", "monitor", "os"]);
  });

  it("areaHomePath goes to the area home in the environment, or to the project list with none", () => {
    expect(areaHomePath("data", "env-1")).toBe("/app/env-1/data-gateway");
    expect(areaHomePath("os", "env-1")).toBe("/app/env-1/dashboard");
    expect(areaHomePath("localization", "env-1")).toBe("/app/env-1/services/language");
    expect(areaHomePath("monitor", "env-1")).toBe("/app/env-1/monitor/dashboard");
    expect(areaHomePath("logic", "env-1")).toBe("/app/env-1/workflow");
    for (const area of ["os", "data", "logic", "localization", "monitor"] as const) {
      expect(areaHomePath(area, null)).toBe("/app/console");
      expect(areaHomePath(area, undefined)).toBe("/app/console");
    }
  });

  it("the monitor tile and the old monitor console home agree", async () => {
    const old = await resolveOldConsoleUrl("monitor", "env-1", "", "", "", async () => true);
    expect(areaHomePath("monitor", "env-1")).toBe(old);
    expect(areaHomeRelative("monitor")).toBe("monitor/dashboard");
  });
});

function Where() {
  const { pathname } = useLocation();
  return <div data-testid="where">{pathname}</div>;
}

function renderLauncher(url = "/app/console") {
  const layout = (
    <>
      <header data-testid="header">header controls</header>
      <AppLauncher />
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
}

const openAndClick = async (name: RegExp) => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("button", { name: /SELISE_BLOCKS_APPS/i }));
  await user.click(await screen.findByRole("button", { name }));
};

describe("AppLauncher", () => {
  beforeEach(() => {
    h.selected = null;
    sessionStorage.clear();
  });

  it("an area tile navigates in-app (project selected)", async () => {
    h.selected = { itemId: "env-1", tenantGroupId: "tg-1" };
    renderLauncher("/app/console");
    await openAndClick(/^data$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-1/data-gateway");
    expect(consumeDeepLink()).toBeNull();
  });

  it("with nothing selected an area tile goes to the project list and remembers the area", async () => {
    renderLauncher("/app/project/tg-1/settings");
    await openAndClick(/^localization$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/console");
    // The deep-link redirect on the environment dashboard applies this once the user opens a project.
    expect(consumeDeepLink()).toBe("services/language");
  });

  it("remembers nothing for the os tile (the dashboard is where a project opens anyway)", async () => {
    renderLauncher("/app/console");
    await openAndClick(/^os$/i);
    expect(consumeDeepLink()).toBeNull();
  });

  it("takes the environment from the URL when the store has none", async () => {
    renderLauncher("/app/env-7");
    await openAndClick(/^logic$/i);
    expect(await screen.findByTestId("where")).toHaveTextContent("/app/env-7/workflow");
  });

  it("is not inside the header, so it never covers the header's controls", async () => {
    renderLauncher("/app/console");
    const trigger = screen.getByRole("button", { name: /SELISE_BLOCKS_APPS/i });
    expect(trigger.closest("header")).toBeNull();
    // Anchored to the bottom corner: the header's control group sits at the top right.
    expect(trigger.className).toMatch(/\bbottom-/);
    expect(trigger.className).not.toMatch(/\btop-/);
  });
});

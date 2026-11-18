import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, RouterProvider } from "react-router";
import { describe, expect, it } from "vitest";

// Real translations: nothing about i18n is mocked. The launcher sits in the shell, so its texts must come from
// what the app registers eagerly (`@/i18n`), not from a namespace only the data routes load.
import "@/i18n";
import osShared from "@/i18n/os.shared.en.json";
import { AppLauncher } from "./app-launcher";
import { LAUNCHER_APPS } from "./launcher";

describe("AppLauncher texts", () => {
  it("keeps every text it uses in os.shared, which is registered at start (data.shared only loads with the data routes)", () => {
    const keys = ["APP_LAUNCHER.SELISE_BLOCKS_APPS", ...LAUNCHER_APPS.flatMap((app) => (app.labelKey ? [app.labelKey] : []))];
    for (const key of keys) expect(osShared, key).toHaveProperty([key]);
  });

  it("shows real labels on an os page, not translation keys", async () => {
    const router = createMemoryRouter([{ path: "*", element: <AppLauncher /> }], {
      initialEntries: ["/app/console"],
    });
    render(<RouterProvider router={router} />);
    const user = userEvent.setup();

    await user.click(screen.getByRole("button", { name: "SELISE Blocks apps" }));

    for (const label of ["OS", "Data", "Logic", "Localization", "Monitor"]) {
      expect(await screen.findByRole("button", { name: label })).toBeInTheDocument();
    }
    expect(document.body.textContent).not.toMatch(/APP_LAUNCHER/);
  });
});

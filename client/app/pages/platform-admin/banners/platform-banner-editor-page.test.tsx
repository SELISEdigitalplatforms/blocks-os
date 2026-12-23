import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  getBanner: vi.fn(),
  saveBanner: vi.fn(),
  showSuccessToast: vi.fn(),
  showErrorToast: vi.fn(),
}));

vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: { getBanner: h.getBanner, saveBanner: h.saveBanner, getBanners: vi.fn() },
}));
vi.mock("@/hooks/use-toast", () => ({
  showSuccessToast: h.showSuccessToast,
  showErrorToast: h.showErrorToast,
}));
vi.mock(
  "@/components/ui-kits/tooltip/tooltip",
  () => import("@/test-utils/__mocks__/tooltip.mock"),
);

import { PlatformBannerEditorPage } from "@/pages/platform-admin/banners/platform-banner-editor-page";

const stored = (overrides: Record<string, unknown> = {}) => ({
  id: "b-1",
  name: "Maintenance",
  message: "We are down on Saturday",
  type: "Warning",
  isClosable: false,
  allApps: false,
  apps: ["blocks-iam"],
  startsAt: "2027-01-10T01:00:00Z",
  endsAt: null,
  isEnabled: true,
  details: { linkText: "Read more", title: "Planned work", content: "**Soon**", autoOpen: true },
  order: 0,
  version: 4,
  status: "Scheduled",
  createdDate: "2026-12-01T10:00:00Z",
  lastUpdatedDate: "2026-12-14T10:00:00Z",
  ...overrides,
});

const httpError = (status: number, errors: Record<string, string> = {}) =>
  Object.assign(new Error(`HTTP ${status}`), { status, errors });

const renderEditor = (path = "/app/env-1/platform-admin/banners/new") => {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route
            path="/app/:itemId/platform-admin/banners/new"
            element={<PlatformBannerEditorPage />}
          />
          <Route
            path="/app/:itemId/platform-admin/banners/:bannerId"
            element={<PlatformBannerEditorPage />}
          />
          <Route path="/app/:itemId/platform-admin/banners" element={<div>banner list</div>} />
        </Routes>
      </MemoryRouter>
    </Wrapper>,
  );
};

const fill = async (label: string, text: string) => {
  const field = screen.getByLabelText(label);
  await userEvent.clear(field);
  if (text) await userEvent.type(field, text);
};

const save = () => userEvent.click(screen.getByRole("button", { name: "Save" }));

const lastRequest = () => h.saveBanner.mock.calls.at(-1)?.[0];

describe("PlatformBannerEditorPage — new banner", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.saveBanner.mockImplementation(async (request: Record<string, unknown>) => ({
      isSuccess: true,
      banner: { ...stored(), ...request, id: "b-new", status: request.isEnabled ? "Live" : "Off" },
    }));
  });

  it("starts with the defaults", () => {
    renderEditor();

    expect(screen.getByRole("heading", { name: "New banner" })).toBeTruthy();
    expect(screen.getByRole("radio", { name: /^Info/ }).getAttribute("aria-checked")).toBe("true");
    expect(
      screen.getByRole("switch", { name: "Users can close it" }).getAttribute("aria-checked"),
    ).toBe("true");
    expect(screen.getByRole("checkbox", { name: "All apps" }).getAttribute("aria-checked")).toBe(
      "true",
    );
    expect(
      screen
        .getByRole("radio", { name: "As soon as it is turned on" })
        .getAttribute("aria-checked"),
    ).toBe("true");
    expect(
      screen
        .getByRole("radio", { name: "No end date: it shows until you turn it off" })
        .getAttribute("aria-checked"),
    ).toBe("true");
    expect(screen.queryByLabelText("Title")).toBeNull();
    expect(screen.getByRole("switch", { name: "Show to users" }).getAttribute("aria-checked")).toBe(
      "false",
    );
    expect(screen.getByRole("button", { name: "Save" })).toHaveProperty("disabled", false);
    expect(screen.getByText("Not saved yet")).toBeTruthy();
  });

  it("checks the fields, lists the problem and moves focus to it", async () => {
    renderEditor();

    await save();

    const summary = await screen.findByText("Fix the fields marked in red, then save again.");
    await waitFor(() => expect(summary.closest("[tabindex='-1']")).toBe(document.activeElement));
    expect(screen.getByText("Give the banner a name.")).toBeTruthy();
    expect(screen.getByText("Enter a message.")).toBeTruthy();
    expect(screen.getByLabelText("Name").getAttribute("aria-invalid")).toBe("true");
    expect(h.saveBanner).not.toHaveBeenCalled();

    await userEvent.click(summary);
    expect(document.activeElement).toBe(screen.getByLabelText("Name"));
  });

  it("needs an app, a start and an end after the start", async () => {
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");
    await userEvent.click(screen.getByRole("checkbox", { name: "All apps" }));
    await userEvent.click(screen.getByRole("radio", { name: "From" }));
    await userEvent.click(screen.getByRole("radio", { name: "Until" }));
    fireEvent.change(screen.getByLabelText("Start date and time"), {
      target: { value: "2027-01-10T10:00" },
    });
    fireEvent.change(screen.getByLabelText("End date and time"), {
      target: { value: "2027-01-10T09:00" },
    });

    await save();

    expect(await screen.findByText("Pick at least one app.")).toBeTruthy();
    expect(screen.getByText("The end must be after the start.")).toBeTruthy();

    fireEvent.change(screen.getByLabelText("Start date and time"), { target: { value: "" } });
    expect(await screen.findByText("Pick a start date and time.")).toBeTruthy();
  });

  it("counts the message, keeps it on one line and flags it past 280", async () => {
    renderEditor();
    const message = screen.getByLabelText("Message");

    await userEvent.type(message, "one{Enter}two");
    expect((message as HTMLTextAreaElement).value).toBe("onetwo");
    fireEvent.change(message, { target: { value: "a\nb\r\nc\u2028d" } });
    expect((message as HTMLTextAreaElement).value).toBe("a b c d");
    expect(screen.getByText("7 / 280")).toBeTruthy();

    fireEvent.change(message, { target: { value: "x".repeat(281) } });
    expect(screen.getByText("281 / 280")).toBeTruthy();
    expect(screen.getByText("Keep the message to 280 characters or fewer.")).toBeTruthy();
  });

  it("saves a minimal banner with details: null and shows the hidden toast", async () => {
    renderEditor();
    await fill("Name", "  Roles update ");
    await fill("Message", " Roles change ");

    await save();

    await waitFor(() => expect(h.saveBanner).toHaveBeenCalledTimes(1));
    expect(lastRequest()).toEqual({
      id: null,
      version: null,
      name: "Roles update",
      message: "Roles change",
      type: "Info",
      isClosable: true,
      reopenAfterHours: 24,
      allApps: true,
      apps: [],
      startsAt: null,
      endsAt: null,
      isEnabled: false,
      details: null,
    });
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Banner saved. Users do not see it.",
    });
    expect(await screen.findByText("banner list")).toBeTruthy();
  });

  it("takes 1 to 720 whole hours, or none, for showing a closed banner again", async () => {
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");
    const label = "Show again after (hours)";
    expect((screen.getByLabelText(label) as HTMLInputElement).value).toBe("24");
    expect(screen.getByText("Yes, shows again after 24 h")).toBeTruthy();

    for (const bad of ["0", "721", "1.5", "abc"]) {
      fireEvent.change(screen.getByLabelText(label), { target: { value: bad } });
      await save();
      expect(
        await screen.findByText("Enter a whole number from 1 to 720, or leave it empty."),
      ).toBeTruthy();
    }
    expect(h.saveBanner).not.toHaveBeenCalled();

    await fill(label, "");
    await save();
    await waitFor(() => expect(h.saveBanner).toHaveBeenCalledTimes(1));
    expect(lastRequest()).toMatchObject({ isClosable: true, reopenAfterHours: null });
  });

  it("hides the hours when users cannot close the banner", async () => {
    renderEditor();
    await userEvent.click(screen.getByRole("switch", { name: "Users can close it" }));
    expect(screen.queryByLabelText("Show again after (hours)")).toBeNull();
  });

  it("sends picked apps, the type, the details window and Show to users", async () => {
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");
    await userEvent.click(screen.getByRole("radio", { name: /^Critical/ }));
    await userEvent.click(screen.getByRole("switch", { name: "Users can close it" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "All apps" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "Studio" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "IAM" }));
    await userEvent.click(screen.getByRole("switch", { name: /^Details window/ }));
    expect((screen.getByLabelText("Link text on the banner") as HTMLInputElement).value).toBe(
      "Learn more",
    );
    await fill("Title", "Planned work");
    fireEvent.change(screen.getByLabelText("Content"), { target: { value: "# Hi\n\n- a" } });
    await userEvent.click(screen.getByRole("switch", { name: "Open it automatically" }));
    await userEvent.click(screen.getByRole("switch", { name: "Show to users" }));

    await save();

    await waitFor(() => expect(h.saveBanner).toHaveBeenCalledTimes(1));
    expect(lastRequest()).toMatchObject({
      type: "Critical",
      isClosable: false,
      reopenAfterHours: null,
      allApps: false,
      apps: ["blocks-iam", "blocks-studio"],
      isEnabled: true,
      details: {
        linkText: "Learn more",
        title: "Planned work",
        content: "# Hi\n\n- a",
        autoOpen: true,
      },
    });
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Banner saved. Users see it within about 5 minutes.",
    });
  });

  it("goes back to Write when the content is too long", async () => {
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");
    await userEvent.click(screen.getByRole("switch", { name: /^Details window/ }));
    await fill("Title", "T");
    fireEvent.change(screen.getByLabelText("Content"), { target: { value: "c".repeat(5001) } });
    await userEvent.click(screen.getByRole("tab", { name: "Preview" }));
    expect(screen.queryByLabelText("Content")).toBeNull();

    await save();

    expect(await screen.findByLabelText("Content")).toBeTruthy();
    expect(screen.getByText("Keep the content to 5,000 characters or fewer.")).toBeTruthy();
    const alerts = screen.getAllByRole("alert").map((alert) => alert.textContent);
    expect(alerts.some((text) => text?.includes("Fix the fields marked in red"))).toBe(true);
  });

  it("needs a title when the details window is on", async () => {
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");
    await userEvent.click(screen.getByRole("switch", { name: /^Details window/ }));

    await save();

    expect(await screen.findByText("Enter a title for the details window.")).toBeTruthy();
    expect(h.saveBanner).not.toHaveBeenCalled();
  });

  it("previews the banner and the details window", async () => {
    renderEditor();
    expect(screen.getByText("Your message appears here.")).toBeTruthy();
    expect(screen.getByText("This is what users see.")).toBeTruthy();

    await fill("Message", "Live soon");
    expect(screen.getAllByText("Live soon").length).toBeGreaterThan(0);
    expect(screen.getByText("Unsaved changes. Users see them only after you save.")).toBeTruthy();

    await userEvent.click(screen.getByRole("switch", { name: /^Details window/ }));
    await fill("Title", "Planned work");
    await userEvent.click(screen.getByRole("button", { name: "Learn more" }));
    expect(await screen.findByRole("heading", { name: "Planned work" })).toBeTruthy();
    expect(screen.getByText("Yes, from the link")).toBeTruthy();
  });

  it.each([
    [
      409,
      {},
      "Someone else changed this banner. Reload it to see their changes, then make yours again.",
    ],
    [404, {}, "This banner no longer exists."],
    [500, {}, "Could not save the banner. Try again."],
    [
      400,
      { Banners: "max" },
      "You already have 100 banners, the most allowed. Delete one you no longer need, then save again.",
    ],
  ])("keeps the input and explains a failed save (%s)", async (status, errors, message) => {
    h.saveBanner.mockRejectedValue(httpError(status, errors));
    renderEditor();
    await fill("Name", "Kept");
    await fill("Message", "Kept message");

    await save();

    expect(await screen.findByText(message, { exact: false })).toBeTruthy();
    expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("Kept");
    expect(screen.queryByText("banner list")).toBeNull();
  });

  it("shows the server's field errors", async () => {
    h.saveBanner.mockRejectedValue(httpError(400, { Apps: "x", "Details.Content": "y" }));
    renderEditor();
    await fill("Name", "N");
    await fill("Message", "M");

    await save();

    expect(await screen.findByText("Pick at least one app.")).toBeTruthy();
    expect(screen.getByText("Fix the fields marked in red, then save again.")).toBeTruthy();
  });

  describe("time zones", () => {
    // The runner pins one time zone (vitest.config) and a test cannot switch it, so the expected
    // values come from the runner's own local time; the E2E run checks a non-UTC browser zone.
    const utc = (date: Date) => date.toISOString().replace(/\.\d{3}Z$/, "Z");
    const pad = (n: number) => String(n).padStart(2, "0");
    const local = (date: Date) =>
      `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;

    it("sends the admin's local start and end as UTC", async () => {
      renderEditor();
      await fill("Name", "N");
      await fill("Message", "M");
      await userEvent.click(screen.getByRole("radio", { name: "From" }));
      await userEvent.click(screen.getByRole("radio", { name: "Until" }));
      fireEvent.change(screen.getByLabelText("Start date and time"), {
        target: { value: "2027-01-09T20:00" },
      });
      fireEvent.change(screen.getByLabelText("End date and time"), {
        target: { value: "2027-07-10T02:00" },
      });

      await save();

      await waitFor(() => expect(h.saveBanner).toHaveBeenCalledTimes(1));
      expect(lastRequest()).toMatchObject({
        startsAt: utc(new Date(2027, 0, 9, 20, 0)),
        endsAt: utc(new Date(2027, 6, 10, 2, 0)),
      });
    });

    it("shows a stored UTC start in the admin's time zone", async () => {
      h.getBanner.mockResolvedValue({ isSuccess: true, banner: stored() });
      renderEditor("/app/env-1/platform-admin/banners/b-1");

      const start = await screen.findByLabelText("Start date and time");
      expect((start as HTMLInputElement).value).toBe(local(new Date("2027-01-10T01:00:00Z")));
    });
  });
});

describe("PlatformBannerEditorPage — existing banner", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.getBanner.mockResolvedValue({ isSuccess: true, banner: stored() });
  });

  it("loads the banner into the form", async () => {
    renderEditor("/app/env-1/platform-admin/banners/b-1");

    expect(await screen.findByRole("heading", { name: "Edit banner" })).toBeTruthy();
    expect(h.getBanner).toHaveBeenCalledWith("b-1");
    expect(((await screen.findByLabelText("Name")) as HTMLInputElement).value).toBe("Maintenance");
    expect(screen.getByRole("radio", { name: /^Warning/ }).getAttribute("aria-checked")).toBe(
      "true",
    );
    expect(screen.getByRole("checkbox", { name: "IAM" }).getAttribute("aria-checked")).toBe("true");
    expect(screen.getByRole("checkbox", { name: "All apps" }).getAttribute("aria-checked")).toBe(
      "false",
    );
    expect((screen.getByLabelText("Title") as HTMLInputElement).value).toBe("Planned work");
    expect(screen.getByText("Yes, opens once by itself")).toBeTruthy();
    expect(screen.getByText("Turns on by itself on 10 Jan 2027, 01:00.")).toBeTruthy();
  });

  it("saves with its id and version and says when it turns on", async () => {
    h.saveBanner.mockResolvedValue({ isSuccess: true, banner: { ...stored(), version: 5 } });
    renderEditor("/app/env-1/platform-admin/banners/b-1");
    await screen.findByLabelText("Name");

    await save();

    await waitFor(() =>
      expect(lastRequest()).toMatchObject({
        id: "b-1",
        version: 4,
        startsAt: "2027-01-10T01:00:00Z",
      }),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Banner saved. It turns on by itself on 10 Jan 2027, 01:00.",
    });
  });

  it("reloads the stored banner after a conflict", async () => {
    h.saveBanner.mockRejectedValue(httpError(409));
    renderEditor("/app/env-1/platform-admin/banners/b-1");
    await screen.findByLabelText("Name");
    await fill("Name", "Mine");
    await save();
    h.getBanner.mockResolvedValue({
      isSuccess: true,
      banner: stored({ name: "Theirs", version: 5 }),
    });

    await userEvent.click(await screen.findByRole("button", { name: "Reload" }));

    await waitFor(() =>
      expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("Theirs"),
    );
    h.saveBanner.mockResolvedValue({ isSuccess: true, banner: stored({ version: 6 }) });
    await save();
    await waitFor(() => expect(lastRequest()).toMatchObject({ version: 5 }));
  });

  it("says when the banner no longer exists", async () => {
    h.getBanner.mockRejectedValue(httpError(404));
    renderEditor("/app/env-1/platform-admin/banners/b-1");

    expect(await screen.findByText("This banner no longer exists.")).toBeTruthy();
    expect(screen.getByRole("link", { name: "Back to banners" }).getAttribute("href")).toBe(
      "/app/env-1/platform-admin/banners",
    );
  });

  it("offers Try again when the banner cannot be loaded", async () => {
    h.getBanner.mockRejectedValueOnce(httpError(500));
    renderEditor("/app/env-1/platform-admin/banners/b-1");

    expect(await screen.findByText("Could not load the banner")).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Try again" }));

    expect(await screen.findByLabelText("Name")).toBeTruthy();
  });
});

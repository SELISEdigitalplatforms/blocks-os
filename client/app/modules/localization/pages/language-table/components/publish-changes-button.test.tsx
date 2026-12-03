import "@/modules/localization/i18n";
import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { PublishStatus } from "@/modules/localization/utils/publish-status";
import { PublishChangesButton } from "./publish-changes-button";

const lastPublished = { at: new Date(Date.now() - 5 * 60_000).toISOString(), by: "Asha" };

const renderButton = (
  status: PublishStatus,
  props: { isSlow?: boolean; disabled?: boolean } = {},
) =>
  render(
    <PublishChangesButton
      status={status}
      isSlow={props.isSlow ?? false}
      disabled={props.disabled ?? false}
      onClick={vi.fn()}
    />,
  );

const button = () => screen.getByRole("button", { name: "Publish Changes" });
const dot = () => screen.queryByTestId("publish-status-dot");

describe("pages/language-table/components/publish-changes-button", () => {
  it.each<PublishStatus>([
    { kind: "unknown" },
    { kind: "clean", lastPublished },
    { kind: "pending" },
    { kind: "publishing" },
    { kind: "failed", lastPublished },
  ])(
    "keeps the accessible name 'Publish Changes' and the outline style when $kind (H12)",
    (status) => {
      renderButton(status);
      expect(button().className).toContain("border");
      expect(button()).toHaveAttribute("data-publish-status", status.kind);
    },
  );

  it("unknown: no dot, no description, enabled as before (C1)", () => {
    renderButton({ kind: "unknown" });
    expect(dot()).toBeNull();
    expect(button()).not.toHaveAttribute("aria-describedby");
    expect(button()).toBeEnabled();
  });

  it("clean: no dot; describes the last publish (H5)", () => {
    renderButton({ kind: "clean", lastPublished });
    expect(dot()).toBeNull();
    expect(button()).toHaveAccessibleDescription(
      "All changes are published. Last published 5 minutes ago by Asha.",
    );
  });

  it("clean with no publish and no change: 'Nothing has been published yet.'", () => {
    renderButton({ kind: "clean" });
    expect(button()).toHaveAccessibleDescription("Nothing has been published yet.");
  });

  it("pending: a warning dot and the pending text (H4)", () => {
    renderButton({ kind: "pending", lastPublished });
    expect(dot()?.className).toContain("bg-warning-500");
    expect(dot()?.className).not.toContain("animate-pulse");
    expect(button()).toHaveAccessibleDescription(
      "Unpublished changes. Apps keep showing the last published texts until you publish. Last published 5 minutes ago by Asha.",
    );
    expect(button()).toBeEnabled();
  });

  it("pending and never published: 'Never published.'", () => {
    renderButton({ kind: "pending" });
    expect(button()).toHaveAccessibleDescription(
      "Unpublished changes. Apps keep showing the last published texts until you publish. Never published.",
    );
  });

  it("publishing: a pulsing dot, a spinner and a disabled button (H9)", () => {
    renderButton({ kind: "publishing" });
    expect(dot()?.className).toContain("animate-pulse");
    expect(button().querySelector(".animate-spin")).not.toBeNull();
    expect(button()).toBeDisabled();
    expect(button()).toHaveAccessibleDescription(
      "Publishing… The language files are being generated.",
    );
  });

  it("failed: an error dot and the failed text (C2)", () => {
    renderButton({ kind: "failed", lastPublished });
    expect(dot()?.className).toContain("bg-base-error");
    expect(button()).toHaveAccessibleDescription(
      "The last publish failed. Publish again to retry.",
    );
  });

  it("after a slow publish: adds the 'taking longer' text (C5)", () => {
    renderButton({ kind: "pending", lastPublished }, { isSlow: true });
    expect(button()).toHaveAccessibleDescription(
      /Publishing is taking longer than usual\. Check History for the result\.$/,
    );
    expect(button()).toBeEnabled();
  });

  it.each<PublishStatus>([{ kind: "pending" }, { kind: "clean" }, { kind: "failed" }])(
    "stays disabled while key actions are disabled, whatever the status ($kind) (C12)",
    (status) => {
      renderButton(status, { disabled: true });
      expect(button()).toBeDisabled();
    },
  );

  it("places the dot at the inline end, so it follows RTL (C15)", () => {
    renderButton({ kind: "pending" });
    expect(dot()?.className).toContain("-end-1");
    expect(dot()).toHaveAttribute("aria-hidden", "true");
  });

  it("announces status changes once, but not the first load (H11)", () => {
    const { rerender } = renderButton({ kind: "unknown" });
    const live = screen.getByRole("status");
    const rerenderWith = (status: PublishStatus) =>
      rerender(
        <PublishChangesButton status={status} isSlow={false} disabled={false} onClick={vi.fn()} />,
      );

    rerenderWith({ kind: "clean" });
    expect(live).toHaveTextContent("");
    rerenderWith({ kind: "pending" });
    expect(live).toHaveTextContent("Unpublished changes");
    rerenderWith({ kind: "pending", lastPublished });
    expect(live).toHaveTextContent("Unpublished changes");
    rerenderWith({ kind: "publishing" });
    expect(live).toHaveTextContent("Publishing…");
    rerenderWith({ kind: "unknown" });
    expect(live).toHaveTextContent("Publishing…");
    rerenderWith({ kind: "clean" });
    expect(live).toHaveTextContent("All changes are published");
    rerenderWith({ kind: "failed" });
    expect(live).toHaveTextContent("The last publish failed");
    expect(live).toHaveAttribute("aria-live", "polite");
  });
});

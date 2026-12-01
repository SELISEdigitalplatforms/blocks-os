import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Accordion } from "@/components/ui-kits/accordion/accordion";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";

vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailConfigUsage: () => ({ data: 0, isLoading: false, isError: false, refetch: vi.fn() }),
}));
vi.mock("@/components/ui-kits/stepper/use-media-query", () => ({ useMediaQuery: () => false }));

import { EmailConfigCard, isProjectDefaultEligible } from "./email-config-card";

const config = (over: Partial<IEmailConfig> = {}): IEmailConfig =>
  ({
    itemId: "g1",
    name: "Gmail Test",
    isDefault: false,
    isInbound: false,
    provider: 0,
    organizationId: "default",
    ...over,
  }) as IEmailConfig;

const renderCard = (
  over: Partial<IEmailConfig>,
  props: Partial<React.ComponentProps<typeof EmailConfigCard>> = {},
) =>
  render(
    <Accordion type="single" collapsible>
      <EmailConfigCard
        config={config(over)}
        isFirst
        showOrganization={false}
        onEdit={vi.fn()}
        onDelete={vi.fn()}
        {...props}
      />
    </Accordion>,
  );

const menuItems = async (name: string) => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("button", { name: `More actions for ${name}` }));
  return { user, items: screen.getAllByRole("menuitem") };
};

describe("isProjectDefaultEligible", () => {
  it("accepts outbound Default organization configurations that aren't the platform record", () => {
    expect(isProjectDefaultEligible(config())).toBe(true);
    expect(isProjectDefaultEligible(config({ organizationId: undefined }))).toBe(true);
    expect(isProjectDefaultEligible(config({ isDefault: true }))).toBe(false);
    expect(isProjectDefaultEligible(config({ isInbound: true }))).toBe(false);
    expect(isProjectDefaultEligible(config({ organizationId: "acme" }))).toBe(false);
  });
});

describe("EmailConfigCard: project default", () => {
  it("shows PLATFORM DEFAULT and PROJECT DEFAULT where the host asks for them (H5)", () => {
    renderCard({ name: "Default", isDefault: true }, { showDefaultChips: true });
    expect(screen.getByRole("button", { name: "Default PLATFORM DEFAULT" })).toBeTruthy();
  });

  it("shows PROJECT DEFAULT as a success chip on the project default (H5)", () => {
    renderCard({ isProjectFallback: true }, { showDefaultChips: true });
    const chip = screen.getByText("PROJECT DEFAULT");
    expect(chip.className).toMatch(/bg-green-100/);
  });

  it("keeps the chips off in other hosts unless organizations are shown", () => {
    renderCard({ isProjectFallback: true });
    expect(screen.queryByText("PROJECT DEFAULT")).toBeNull();
  });

  it("orders Set as project default after Assign templates and before Edit (H1)", async () => {
    const onToggle = vi.fn();
    renderCard({}, { onAssign: vi.fn(), onToggleProjectDefault: onToggle });
    const { user, items } = await menuItems("Gmail Test");
    expect(items.map((item) => item.textContent)).toEqual([
      "Assign templates",
      "Set as project default",
      "Edit",
      "Delete",
    ]);
    await user.click(items[1]);
    expect(onToggle).toHaveBeenCalledTimes(1);
  });

  it("offers Remove as project default on the project default (H3)", async () => {
    renderCard({ isProjectFallback: true }, { onToggleProjectDefault: vi.fn() });
    const { items } = await menuItems("Gmail Test");
    expect(items.map((item) => item.textContent)).toContain("Remove as project default");
  });

  it("disables the item while its request is pending (C14)", async () => {
    const onToggle = vi.fn();
    renderCard({}, { onToggleProjectDefault: onToggle, projectDefaultPending: true });
    const { items } = await menuItems("Gmail Test");
    const item = items.find((i) => i.textContent === "Set as project default")!;
    expect(item.hasAttribute("data-disabled")).toBe(true);
  });

  it("never offers it on the platform record, inbound or another organization's cards (C13)", async () => {
    for (const [index, over] of [
      { name: "Default", isDefault: true },
      { name: "Inbox", isInbound: true },
      { name: "Acme SMTP", organizationId: "acme" },
    ].entries()) {
      const { unmount } = renderCard(over, { onToggleProjectDefault: vi.fn() });
      const { items } = await menuItems(over.name);
      expect(
        items.map((item) => item.textContent),
        String(index),
      ).not.toContain("Set as project default");
      unmount();
    }
  });
});

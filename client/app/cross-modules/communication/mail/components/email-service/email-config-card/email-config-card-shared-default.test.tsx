import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Accordion } from "@/components/ui-kits/accordion/accordion";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";

const names: Record<string, string> = {
  acme: "Acme Corp",
  globex: "Globex",
  initech: "Initech",
  umbrella: "Umbrella Ltd",
  wayne: "Wayne Enterprises",
};

vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailConfigUsage: () => ({ data: 0, isLoading: false, isError: false, refetch: vi.fn() }),
}));
vi.mock("@blocks-communication/mail/hooks/use-email-organization", () => ({
  useOrganizationName: (id: string) => names[id] ?? id,
}));
vi.mock("@/components/ui-kits/stepper/use-media-query", () => ({ useMediaQuery: () => false }));

import { EmailConfigCard, isSharedDefaultEligible } from "./email-config-card";

const config = (over: Partial<IEmailConfig> = {}): IEmailConfig =>
  ({
    itemId: "g2",
    name: "Gamil Test 2",
    isDefault: false,
    isInbound: false,
    provider: 0,
    organizationId: "default",
    ...over,
  }) as IEmailConfig;

const renderCard = (
  over: Partial<IEmailConfig>,
  props: Partial<React.ComponentProps<typeof EmailConfigCard>> = {},
  expanded = false,
) =>
  render(
    <Accordion type="single" collapsible defaultValue={expanded ? "g2" : undefined}>
      <EmailConfigCard
        config={config(over)}
        isFirst
        showOrganization
        showDefaultChips
        onEdit={vi.fn()}
        onDelete={vi.fn()}
        {...props}
      />
    </Accordion>,
  );

const menuItems = async (name = "Gamil Test 2") => {
  const user = userEvent.setup();
  await user.click(screen.getByRole("button", { name: `More actions for ${name}` }));
  return { user, items: screen.getAllByRole("menuitem") };
};

const acmePage = (
  over: Partial<NonNullable<React.ComponentProps<typeof EmailConfigCard>["sharedFor"]>> = {},
) => ({
  id: "acme",
  name: "Acme Corp",
  onToggle: vi.fn(),
  pending: false,
  ...over,
});

describe("isSharedDefaultEligible", () => {
  it("accepts outbound Default organization configurations that aren't the platform or project default (D6)", () => {
    expect(isSharedDefaultEligible(config())).toBe(true);
    expect(isSharedDefaultEligible(config({ isProjectFallback: true }))).toBe(false);
    expect(isSharedDefaultEligible(config({ isDefault: true }))).toBe(false);
    expect(isSharedDefaultEligible(config({ isInbound: true }))).toBe(false);
    expect(isSharedDefaultEligible(config({ organizationId: "acme" }))).toBe(false);
  });
});

describe("EmailConfigCard: Default organization page (design F)", () => {
  it("shows DEFAULT FOR N ORGS as an outline chip, and none for an empty list (H2)", () => {
    const { unmount } = renderCard(
      { defaultForOrganizationIds: ["acme", "globex", "initech"] },
      { onDefaultForOrganizations: vi.fn() },
    );
    const chip = screen.getByText("DEFAULT FOR 3 ORGS");
    expect(chip.className).toMatch(/text-foreground/);
    unmount();

    renderCard({ defaultForOrganizationIds: [] }, { onDefaultForOrganizations: vi.fn() });
    expect(screen.queryByText(/^DEFAULT FOR/)).toBeNull();
  });

  it("orders Default for organizations… after Assign templates and before the project default (H1)", async () => {
    const onDefaultFor = vi.fn();
    renderCard(
      {},
      {
        onAssign: vi.fn(),
        onToggleProjectDefault: vi.fn(),
        onDefaultForOrganizations: onDefaultFor,
      },
    );
    const { user, items } = await menuItems();
    expect(items.map((item) => item.textContent)).toEqual([
      "Assign templates",
      "Default for organizations…",
      "Set as project default",
      "Edit",
      "Delete",
    ]);
    await user.click(items[1]);
    expect(onDefaultFor).toHaveBeenCalledTimes(1);
  });

  it("never offers it on the project default, the platform record, inbound or another organization's cards (C4, C14)", async () => {
    for (const over of [
      { name: "Project SMTP", isProjectFallback: true },
      { name: "Default", isDefault: true },
      { name: "Inbox", isInbound: true },
      { name: "Acme SMTP", organizationId: "acme" },
    ]) {
      const { unmount } = renderCard(over, { onDefaultForOrganizations: vi.fn() });
      const { items } = await menuItems(over.name);
      expect(items.map((item) => item.textContent)).not.toContain("Default for organizations…");
      unmount();
    }
  });

  it("never shows the item, the chip or the row without the host asking (C14)", async () => {
    renderCard({ defaultForOrganizationIds: ["acme"] }, {}, true);
    expect(screen.queryByText(/^DEFAULT FOR/)).toBeNull();
    expect(screen.queryByText("Default for")).toBeNull();
    const { items } = await menuItems();
    expect(items.map((item) => item.textContent)).not.toContain("Default for organizations…");
  });

  it("lists up to three organizations in the Default for row, then how many more, with Change (H15)", async () => {
    const onDefaultFor = vi.fn();
    renderCard(
      { defaultForOrganizationIds: ["acme", "globex", "initech", "umbrella", "wayne"] },
      { onDefaultForOrganizations: onDefaultFor },
      true,
    );
    const label = screen.getByText("Default for");
    const value = label.nextElementSibling as HTMLElement;
    // Names joined by the i18n list separator; "and N more" and Change are spaced by margin, not text.
    expect(value.textContent).toBe("Acme Corp, Globex, Initechand 2 moreChange");
    expect(within(value).getByText("and 2 more").className).toContain("ml-1");
    await userEvent.setup().click(screen.getByRole("button", { name: "Change" }));
    expect(onDefaultFor).toHaveBeenCalledTimes(1);
  });

  it("lists every organization when there are three or fewer", () => {
    renderCard(
      { defaultForOrganizationIds: ["acme"] },
      { onDefaultForOrganizations: vi.fn() },
      true,
    );
    expect(screen.getByText("Default for").nextElementSibling?.textContent).toBe("Acme CorpChange");
  });

  it("shows the row without Change on a card that can't open the dialog (C4)", () => {
    renderCard(
      { isProjectFallback: true, defaultForOrganizationIds: ["acme"] },
      { onDefaultForOrganizations: vi.fn() },
      true,
    );
    expect(screen.getByText("Default for").nextElementSibling?.textContent).toBe("Acme Corp");
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();
  });

  it("hides the row for an empty list (H15)", () => {
    renderCard({}, { onDefaultForOrganizations: vi.fn() }, true);
    expect(screen.queryByText("Default for")).toBeNull();
  });
});

describe("EmailConfigCard: an organization's page (design H)", () => {
  it("offers Use as the organization's default when it isn't listed (H5)", async () => {
    const page = acmePage();
    renderCard({ defaultForOrganizationIds: [] }, { onAssign: vi.fn(), sharedFor: page });
    expect(screen.queryByText("ORG DEFAULT")).toBeNull();
    const { user, items } = await menuItems();
    expect(items.map((item) => item.textContent)).toEqual([
      "Assign templates",
      "Use as Acme Corp's default",
      "Edit",
      "Delete",
    ]);
    await user.click(items[1]);
    expect(page.onToggle).toHaveBeenCalledTimes(1);
  });

  it("shows ORG DEFAULT and offers Stop using when it is listed and the organization has no own default (H5, H6)", async () => {
    renderCard({ defaultForOrganizationIds: ["acme"] }, { sharedFor: acmePage() });
    expect(screen.getByText("ORG DEFAULT").className).toMatch(/bg-blue-50/);
    expect(screen.queryByText("ASSIGNED · NOT IN USE")).toBeNull();
    const { items } = await menuItems();
    expect(items.map((item) => item.textContent)).toContain("Stop using as Acme Corp's default");
  });

  it("shows ASSIGNED · NOT IN USE and why when the organization has its own default (H7)", () => {
    renderCard(
      { defaultForOrganizationIds: ["acme"] },
      { sharedFor: acmePage({ ownDefaultName: "Acme SES" }) },
    );
    expect(screen.queryByText("ORG DEFAULT")).toBeNull();
    expect(screen.getByText("ASSIGNED · NOT IN USE").className).toMatch(/text-foreground/);
    expect(screen.getByText("Acme SES, Acme Corp's own default, comes first.")).toBeTruthy();
  });

  it("shows no chip when another organization's own default exists but this one isn't listed", () => {
    renderCard(
      { defaultForOrganizationIds: [] },
      { sharedFor: acmePage({ ownDefaultName: "Acme SES" }) },
    );
    expect(screen.queryByText("ASSIGNED · NOT IN USE")).toBeNull();
    expect(screen.queryByText(/comes first/)).toBeNull();
  });

  it("disables the item while its request is pending", async () => {
    renderCard({}, { sharedFor: acmePage({ pending: true }) });
    const { items } = await menuItems();
    const item = items.find((i) => i.textContent === "Use as Acme Corp's default");
    expect(item?.hasAttribute("data-disabled")).toBe(true);
  });

  it("never offers it on the project default, the platform record or inbound cards (C14)", async () => {
    for (const over of [
      { name: "Project SMTP", isProjectFallback: true },
      { name: "Default", isDefault: true },
      { name: "Inbox", isInbound: true },
    ]) {
      const { unmount } = renderCard(over, { sharedFor: acmePage() });
      const { items } = await menuItems(over.name);
      expect(items.map((item) => item.textContent).join("|")).not.toMatch(/Acme Corp's default/);
      unmount();
    }
  });

  it("keeps a single ORG DEFAULT on a card that is also its organization's own default", () => {
    renderCard(
      { isOrganizationDefault: true, defaultForOrganizationIds: ["acme"] },
      { sharedFor: acmePage() },
    );
    expect(screen.getAllByText("ORG DEFAULT")).toHaveLength(1);
  });
});

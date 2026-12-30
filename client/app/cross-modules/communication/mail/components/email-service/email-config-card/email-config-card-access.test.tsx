import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Accordion } from "@/components/ui-kits/accordion/accordion";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailConfigUsage: () => ({ data: 0, isLoading: false, isError: false, refetch: vi.fn() }),
}));

import { EmailConfigCard } from "./email-config-card";

const config = {
  itemId: "c1",
  name: "Acme SMTP",
  isDefault: false,
  isInbound: false,
  provider: 0,
} as IEmailConfig;

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <Accordion type="single" collapsible>
        <EmailConfigCard
          config={config}
          isFirst
          showOrganization={false}
          onEdit={vi.fn()}
          onDelete={vi.fn()}
          onAssign={vi.fn()}
        />
      </Accordion>
    </WithGrants>,
  );

const menuItems = async () => {
  await userEvent.setup().click(screen.getByRole("button", { name: "More actions for Acme SMTP" }));
  return screen.getAllByRole("menuitem").map((item) => item.textContent);
};

describe("EmailConfigCard access (SPEC37 H13)", () => {
  it("view only: no menu at all", () => {
    renderAs(["email::view"]);
    expect(screen.queryByRole("button", { name: "More actions for Acme SMTP" })).toBeNull();
  });

  it("manage: assign and edit, but not delete", async () => {
    renderAs(["email::view", "email::manage"]);
    expect(await menuItems()).toEqual(["Assign templates", "Edit"]);
  });

  it("delete: only delete", async () => {
    renderAs(["email::view", "email::delete"]);
    expect(await menuItems()).toEqual(["Delete"]);
  });
});

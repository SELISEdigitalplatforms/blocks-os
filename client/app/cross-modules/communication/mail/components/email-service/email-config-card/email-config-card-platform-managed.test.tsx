import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Accordion } from "@/components/ui-kits/accordion/accordion";
import type { IEmailConfig } from "@blocks-communication/mail/models/email";

vi.mock("@blocks-communication/mail/hooks/use-email-config", () => ({
  useGetEmailConfigUsage: () => ({ data: 0, isLoading: false, isError: false, refetch: vi.fn() }),
}));
vi.mock("@/components/ui-kits/stepper/use-media-query", () => ({ useMediaQuery: () => false }));

import { EmailConfigCard } from "./email-config-card";

const config = (over: Partial<IEmailConfig> = {}): IEmailConfig =>
  ({
    itemId: "ee01ceae-6332-4e83-b5f3-92a5abd9b326",
    name: "Default",
    isDefault: true,
    isInbound: false,
    provider: 0,
    host: "",
    port: 0,
    senderName: "Blocks Platform",
    senderAddress: "noreply@example.com",
    senderUserName: "",
    organizationId: "default",
    ...over,
  }) as IEmailConfig;

const openCard = async (over: Partial<IEmailConfig>) => {
  render(
    <Accordion type="single" collapsible>
      <EmailConfigCard
        config={config(over)}
        isFirst
        showOrganization={false}
        onEdit={vi.fn()}
        onDelete={vi.fn()}
      />
    </Accordion>,
  );
  await userEvent.setup().click(screen.getByRole("button", { name: /^Default/ }));
};

describe("EmailConfigCard: platform-managed default", () => {
  it("shows the sender and a managed-by-Blocks note, not host, port or credentials", async () => {
    await openCard({ isPlatformManaged: true });
    expect(screen.getByText(/Sent through the Blocks platform mail service/)).toBeTruthy();
    expect(screen.getByText("Blocks Platform")).toBeTruthy();
    expect(screen.getByText("noreply@example.com")).toBeTruthy();
    expect(screen.queryByText("Host")).toBeNull();
    expect(screen.queryByText("Port")).toBeNull();
    expect(screen.queryByText("Account Password")).toBeNull();
  });

  it("keeps the full details for a default that holds its own credential", async () => {
    await openCard({ isPlatformManaged: false, host: "smtp.example.com", port: 587 });
    expect(screen.getByText("smtp.example.com")).toBeTruthy();
    expect(screen.queryByText(/Sent through the Blocks platform mail service/)).toBeNull();
  });
});

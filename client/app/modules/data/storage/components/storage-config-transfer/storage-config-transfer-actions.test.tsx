import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";

import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { StorageConfigTransferActions } from "@/modules/data/storage/components/storage-config-transfer/storage-config-transfer-actions";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <QueryClientProvider client={new QueryClient()}>
        <TooltipProvider>
          <StorageConfigTransferActions canExport />
        </TooltipProvider>
      </QueryClientProvider>
    </WithGrants>,
  );

describe("StorageConfigTransferActions (#562)", () => {
  it("gives a member without storage::edit the export only", () => {
    renderAs(["storage::view"]);

    expect(screen.queryByRole("button", { name: /Import/ })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Export/ })).toBeEnabled();
  });

  it("gives a member with storage::edit both", () => {
    renderAs(["storage::view", "storage::edit"]);

    expect(screen.getByRole("button", { name: /Import/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Export/ })).toBeInTheDocument();
  });
});

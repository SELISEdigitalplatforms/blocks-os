import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { Table, TableBody } from "@/components/ui-kits/table/table";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import type { INotificationConfigRow } from "../models/notification-config.model";
import { NotificationConfigRow } from "./notification-config-row";

const config = {
  itemId: "c-1",
  name: "Realtime alerts",
  channelToNotify: 0,
  notificationType: 1,
  enablePersistence: true,
} as unknown as INotificationConfigRow;

const renderAs = (grants: string[]) =>
  render(
    <WithGrants grants={grants}>
      <Table>
        <TableBody>
          <NotificationConfigRow config={config} onEdit={vi.fn()} onDelete={vi.fn()} />
        </TableBody>
      </Table>
    </WithGrants>,
  );

const menuItems = async () => {
  await userEvent.setup().click(screen.getByRole("button", { name: /Realtime alerts/ }));
  return screen.getAllByRole("menuitem").map((item) => item.textContent);
};

describe("NotificationConfigRow access (SPEC37 H13)", () => {
  it("view only: no row menu", () => {
    renderAs(["notification::view"]);
    expect(screen.queryByRole("button", { name: /Realtime alerts/ })).toBeNull();
  });

  it("manage: Edit only", async () => {
    renderAs(["notification::view", "notification::manage"]);
    expect(await menuItems()).toEqual(["Edit"]);
  });

  it("delete: Delete only", async () => {
    renderAs(["notification::view", "notification::delete"]);
    expect(await menuItems()).toEqual(["Delete"]);
  });
});

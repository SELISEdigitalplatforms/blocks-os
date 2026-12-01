import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import userEvent from "@testing-library/user-event";
import { ProjectOverview } from "./overview";

describe("ProjectOverview", () => {
  it("shows the project title without the overview subtitle or a status badge", () => {
    const { container } = render(<ProjectOverview name="Storefront" tenantId="tenant-1" />);
    expect(screen.getByRole("heading", { name: "Storefront" })).toBeTruthy();
    expect(screen.queryByText("Project overview and insights")).toBeNull();
    expect(container.querySelector("sup")).toBeNull();
    expect(screen.queryByText("Active")).toBeNull();
    expect(screen.queryByText("Disabled")).toBeNull();
  });

  it("copies the full project key while keeping the subtitle masked", async () => {
    const user = userEvent.setup();
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined);
    Object.defineProperty(window, "isSecureContext", { value: true, configurable: true });
    const tenantId = "P62e0ad88935f415ca69a98fbe8ecb6b5";
    render(<ProjectOverview name="Storefront" tenantId={tenantId} />);
    expect(screen.queryByText(tenantId)).toBeNull();
    await user.click(screen.getByRole("button", { name: "Copy project key" }));
    expect(writeText).toHaveBeenCalledWith(tenantId);
  });
});

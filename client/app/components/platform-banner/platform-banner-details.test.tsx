import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { PlatformBannerDetails } from "@/components/platform-banner/platform-banner-details";

function Harness() {
  const [open, setOpen] = useState(true);
  return (
    <Dialog open={open} onOpenChange={setOpen}>
      {open && <PlatformBannerDetails details={{ title: "Planned work", content: "**Soon**" }} />}
    </Dialog>
  );
}

describe("PlatformBannerDetails", () => {
  it("is a dialog named by its title, with formatted content, that Close closes", async () => {
    render(<Harness />);

    const dialog = screen.getByRole("dialog", { name: "Planned work" });
    expect(dialog.querySelector("strong")?.textContent).toBe("Soon");

    const closeButtons = screen.getAllByRole("button", { name: "Close" });
    await userEvent.click(closeButtons[closeButtons.length - 1]);

    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("renders in place for the preview, with the placeholder for an empty title", () => {
    render(
      <PlatformBannerDetails
        inline
        details={{ title: " ", content: "Body text" }}
        titlePlaceholder="Your title appears here"
      />,
    );

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(screen.getByRole("heading", { name: "Your title appears here" })).toBeTruthy();
    expect(screen.getByText("Body text")).toBeTruthy();
  });
});

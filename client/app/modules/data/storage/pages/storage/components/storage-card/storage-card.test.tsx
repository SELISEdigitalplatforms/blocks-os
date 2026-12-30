import { describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { StorageCard, StorageCardData } from "@/modules/data/storage/pages/storage/components/storage-card/storage-card";

function makeData(overrides: Partial<StorageCardData> = {}): StorageCardData {
  return {
    id: "cfg-1",
    provider: "AWS",
    title: "My bucket",
    ...overrides,
  };
}

describe("StorageCard", () => {
  it("renders the configuration name as the card heading with the full name in title", () => {
    render(<StorageCard data={makeData()} />);
    const heading = screen.getByRole("heading", { level: 3, name: "My bucket" });
    expect(heading).toHaveAttribute("title", "My bucket");
  });

  it("shows the provider label and icon on the line under the name", () => {
    const { container } = render(<StorageCard data={makeData()} />);
    const heading = screen.getByRole("heading", { name: "My bucket" });
    const providerLine = heading.nextElementSibling as HTMLElement;
    expect(providerLine).toHaveTextContent("AWS");
    expect(providerLine).toHaveClass("mt-1", "gap-1.5", "text-sm", "text-muted-foreground");
    expect(providerLine.querySelector("img")).toHaveAttribute("src", "/assets/images/amazon.png");
    expect(container).not.toHaveTextContent("SFTP");
    // The 40 px tile on the left is gone: the icon sits in the provider line.
    expect(container.querySelector(".h-10.w-10")).not.toBeInTheDocument();
    expect(container.querySelectorAll("img")).toHaveLength(1);
  });

  it("labels the legacy Amazon value as AWS with the orange tile", () => {
    const { container } = render(<StorageCard data={makeData({ provider: "Amazon" })} />);
    expect(screen.getByText("AWS")).toBeInTheDocument();
    expect(container.querySelector("img")?.parentElement).toHaveClass("bg-orange-100", "text-orange-600");
  });

  it.each([
    ["Azure", "Azure"],
    ["S3Compatible", "AWS S3 Compatible"],
    ["SftpStorage", "SFTP"],
  ])("labels %s as %s", (provider, label) => {
    render(<StorageCard data={makeData({ provider })} />);
    expect(screen.getByText(label, { exact: true })).toBeInTheDocument();
  });

  it("reads the provider once: the provider image is decorative", () => {
    render(<StorageCard data={makeData({ provider: "Azure" })} />);
    expect(screen.queryByRole("img")).not.toBeInTheDocument();
    expect(screen.getAllByText("Azure")).toHaveLength(1);
  });

  it("shows an unknown provider as Other with its stored value in a tooltip on focus", async () => {
    const user = userEvent.setup();
    render(
      <TooltipProvider>
        <StorageCard data={makeData({ provider: "aws-x", title: "Odd" })} />
      </TooltipProvider>,
    );
    expect(screen.getByRole("heading", { name: "Odd" })).toBeInTheDocument();
    expect(screen.getByText("Other")).toBeInTheDocument();
    expect(screen.queryByText("SFTP")).not.toBeInTheDocument();
    await user.tab();
    expect(screen.getByText("Other")).toHaveFocus();
    expect(await screen.findByRole("tooltip")).toHaveTextContent("aws-x");
    // The tooltip trigger is not a button: the menu trigger stays the card's only button.
    expect(screen.getAllByRole("button")).toHaveLength(1);
  });

  it("clamps a long name to two lines and keeps the full name in title", () => {
    const longName = "A configuration name that is long enough to need more than two lines ".repeat(3);
    render(<StorageCard data={makeData({ title: longName })} />);
    const heading = screen.getByRole("heading", { level: 3 });
    expect(heading).toHaveClass("line-clamp-2", "break-words");
    expect(heading).toHaveAttribute("title", longName);
    expect(heading.parentElement).toHaveClass("min-w-0", "flex-1");
  });

  it("renders markup in the name as text", () => {
    const markup = "<img src=x onerror=alert(1)>";
    const { container } = render(<StorageCard data={makeData({ title: markup })} />);
    expect(screen.getByRole("heading", { name: markup })).toBeInTheDocument();
    expect(container.querySelector('img[src="x"]')).not.toBeInTheDocument();
  });

  it("keeps the menu trigger as the card's only and last button", () => {
    const { container } = render(<StorageCard data={makeData()} />);
    const buttons = container.querySelectorAll("button");
    expect(buttons).toHaveLength(1);
    expect(buttons[0]).toHaveAttribute("aria-haspopup", "menu");
  });

  it("calls onClick with the id when the card is clicked", async () => {
    const user = userEvent.setup();
    const onClick = vi.fn();
    render(<StorageCard data={makeData()} onClick={onClick} />);
    await user.click(screen.getByText("My bucket"));
    expect(onClick).toHaveBeenCalledWith("cfg-1");
  });

  it("calls onViewDetails from the dropdown menu", async () => {
    const user = userEvent.setup();
    const onViewDetails = vi.fn();
    render(<StorageCard data={makeData()} onViewDetails={onViewDetails} />);
    // open the menu (the trigger is the only button rendered directly)
    await user.click(screen.getByRole("button"));
    await user.click(await screen.findByText("View Details"));
    expect(onViewDetails).toHaveBeenCalledWith("cfg-1");
  });

  it("calls onEdit from the dropdown menu without opening the card", async () => {
    const user = userEvent.setup();
    const onEdit = vi.fn();
    const onClick = vi.fn();
    render(<StorageCard data={makeData()} onEdit={onEdit} onClick={onClick} />);
    await user.click(screen.getByRole("button"));
    await user.click(await screen.findByText("Edit"));
    expect(onEdit).toHaveBeenCalledWith("cfg-1");
    expect(onClick).not.toHaveBeenCalled();
  });

  it("offers no Edit without an edit handler", async () => {
    const user = userEvent.setup();
    render(<StorageCard data={makeData()} />);
    await user.click(screen.getByRole("button"));
    await screen.findByText("View Details");
    expect(screen.queryByText("Edit")).not.toBeInTheDocument();
  });
});

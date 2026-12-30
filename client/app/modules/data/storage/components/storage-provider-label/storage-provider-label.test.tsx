import { describe, expect, it } from "vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { StorageProviderLabel } from "@/modules/data/storage/components/storage-provider-label/storage-provider-label";

function renderLabel(props: React.ComponentProps<typeof StorageProviderLabel>) {
  return render(
    <TooltipProvider>
      <StorageProviderLabel {...props} />
    </TooltipProvider>,
  );
}

describe("StorageProviderLabel", () => {
  it("shows the AWS label with a decorative AWS image and the orange tile", () => {
    const { container } = renderLabel({ value: "AWS" });
    expect(screen.getByText("AWS")).toBeInTheDocument();
    const image = container.querySelector("img") as HTMLImageElement;
    expect(image).toHaveAttribute("src", "/assets/images/amazon.png");
    expect(image).toHaveAttribute("alt", "");
    // The image is not announced: the label is read once.
    expect(screen.queryByRole("img")).not.toBeInTheDocument();
    expect(image.parentElement).toHaveClass(
      "bg-orange-100",
      "text-orange-600",
      "dark:bg-orange-900/20",
    );
    expect(image.parentElement).toHaveAttribute("aria-hidden", "true");
  });

  it("labels the legacy Amazon value as AWS", () => {
    renderLabel({ value: "Amazon" });
    expect(screen.getByText("AWS")).toBeInTheDocument();
  });

  it.each([
    ["Azure", "Azure", "/assets/images/azure.png", "bg-blue-100"],
    ["S3Compatible", "AWS S3 Compatible", "/assets/images/amazon.png", "bg-purple-100"],
  ])("shows %s as %s with its image and colour", (value, label, src, colorClass) => {
    const { container } = renderLabel({ value });
    expect(screen.getByText(label)).toBeInTheDocument();
    const image = container.querySelector("img") as HTMLImageElement;
    expect(image).toHaveAttribute("src", src);
    expect(image.parentElement).toHaveClass(colorClass);
  });

  it("shows SFTP with the package icon and the green tile", () => {
    const { container } = renderLabel({ value: "SftpStorage" });
    expect(screen.getByText("SFTP")).toBeInTheDocument();
    const icon = container.querySelector("svg.lucide-package-open");
    expect(icon).toBeInTheDocument();
    expect(icon).toHaveAttribute("aria-hidden", "true");
    expect(icon?.parentElement).toHaveClass("bg-green-100");
  });

  it("uses the card size by default and the drawer size on request", () => {
    const { container, unmount } = renderLabel({ value: "AWS" });
    expect(container.querySelector("img")?.parentElement).toHaveClass("h-5", "w-5");
    expect(container.querySelector("img")).toHaveClass("h-3.5", "w-3.5");
    unmount();
    const drawer = renderLabel({ value: "AWS", size: "md", labelClassName: "text-sm font-medium" });
    expect(drawer.container.querySelector("img")?.parentElement).toHaveClass("h-8", "w-8");
    expect(drawer.container.querySelector("img")).toHaveClass("h-4", "w-4");
    expect(screen.getByText("AWS")).toHaveClass("text-sm", "font-medium");
  });

  it("shows an unknown value as Other with the neutral drive icon, never SFTP", () => {
    const { container } = renderLabel({ value: "aws-x" });
    expect(screen.getByText("Other")).toBeInTheDocument();
    expect(screen.queryByText("SFTP")).not.toBeInTheDocument();
    const icon = container.querySelector("svg.lucide-hard-drive");
    expect(icon).toBeInTheDocument();
    expect(icon?.parentElement).toHaveClass("bg-muted", "text-muted-foreground");
    expect(container.querySelector("img")).not.toBeInTheDocument();
  });

  it("shows the stored value of Other in a tooltip on keyboard focus, without a button", async () => {
    const user = userEvent.setup();
    renderLabel({ value: "aws-x" });
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
    await user.tab();
    expect(screen.getByText("Other")).toHaveFocus();
    expect(await screen.findByRole("tooltip")).toHaveTextContent("aws-x");
  });

  it("shows the stored value of Other in a tooltip on hover", async () => {
    const user = userEvent.setup();
    renderLabel({ value: "weird" });
    await user.hover(screen.getByText("Other"));
    expect(await screen.findByRole("tooltip")).toHaveTextContent("weird");
  });

  it.each([
    ["empty", ""],
    ["missing", undefined],
  ])("adds no tooltip when the stored value is %s", async (_, value) => {
    const user = userEvent.setup();
    renderLabel({ value });
    expect(screen.getByText("Other")).not.toHaveAttribute("tabindex");
    await user.tab();
    await user.hover(screen.getByText("Other"));
    expect(screen.queryByRole("tooltip")).not.toBeInTheDocument();
  });

  it("renders markup in the stored value as plain text", async () => {
    const user = userEvent.setup();
    const markup = "<img src=x onerror=alert(1)>";
    const { container } = renderLabel({ value: markup });
    await user.tab();
    expect(await screen.findByRole("tooltip")).toHaveTextContent(markup);
    expect(container.querySelector("img")).not.toBeInTheDocument();
    expect(document.querySelector('img[src="x"]')).not.toBeInTheDocument();
  });
});

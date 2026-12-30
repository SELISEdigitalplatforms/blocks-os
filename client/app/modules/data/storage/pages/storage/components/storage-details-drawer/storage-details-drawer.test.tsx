import { describe, expect, it, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import type { IStorageConfiguration } from "@/modules/data/storage/models/storage.model";
import { StorageDetailsDrawer } from "@/modules/data/storage/pages/storage/components/storage-details-drawer/storage-details-drawer";

function makeStorage(overrides: Partial<IStorageConfiguration> = {}): IStorageConfiguration {
  return {
    name: "My Bucket",
    storageStrategy: "Amazon",
    createdBy: "",
    lastUpdatedDate: "2024-01-02T10:00:00.000Z",
    createdDate: "2024-01-01T10:00:00.000Z",
    ...overrides,
  } as IStorageConfiguration;
}

describe("StorageDetailsDrawer", () => {
  it("renders nothing when storage is null", () => {
    const { container } = render(
      <StorageDetailsDrawer open onOpenChange={vi.fn()} storage={null} />,
    );
    expect(container).toBeEmptyDOMElement();
  });

  it("renders the configuration name and provider label for Amazon", () => {
    render(
      <StorageDetailsDrawer open onOpenChange={vi.fn()} storage={makeStorage()} />,
    );
    expect(screen.getByText("My Bucket")).toBeInTheDocument();
    expect(screen.getByText("AWS")).toBeInTheDocument();
  });

  it("labels an AWS configuration as AWS, with the AWS image", () => {
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({ storageStrategy: "AWS" })}
      />,
    );
    expect(screen.getByText("AWS", { exact: true })).toHaveClass("text-sm", "font-medium");
    const image = document.querySelector('img[src="/assets/images/amazon.png"]');
    expect(image).toHaveAttribute("alt", "");
    expect(image?.parentElement).toHaveClass("h-8", "w-8", "bg-orange-100", "dark:bg-orange-900/20");
    expect(screen.queryByText("SFTP")).not.toBeInTheDocument();
  });

  it("labels an unknown provider value as Other with the stored value in a tooltip", async () => {
    render(
      <TooltipProvider>
        <StorageDetailsDrawer
          open
          onOpenChange={vi.fn()}
          storage={makeStorage({ storageStrategy: "aws-x" as IStorageConfiguration["storageStrategy"] })}
        />
      </TooltipProvider>,
    );
    const other = screen.getByText("Other");
    expect(screen.queryByText("SFTP")).not.toBeInTheDocument();
    expect(screen.queryByText("aws-x")).not.toBeInTheDocument();
    act(() => other.focus());
    expect(await screen.findByRole("tooltip")).toHaveTextContent("aws-x");
  });

  it("renders markup in the name and the stored value as text", async () => {
    const markup = "<img src=x onerror=alert(1)>";
    render(
      <TooltipProvider>
        <StorageDetailsDrawer
          open
          onOpenChange={vi.fn()}
          storage={makeStorage({
            name: markup,
            storageStrategy: markup as IStorageConfiguration["storageStrategy"],
          })}
        />
      </TooltipProvider>,
    );
    expect(screen.getByText(markup)).toBeInTheDocument();
    act(() => screen.getByText("Other").focus());
    expect(await screen.findByRole("tooltip")).toHaveTextContent(markup);
    expect(document.querySelector('img[src="x"]')).not.toBeInTheDocument();
  });

  it("maps SftpStorage to the SFTP label", () => {
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({ storageStrategy: "SftpStorage" })}
      />,
    );
    expect(screen.getByText("SFTP")).toBeInTheDocument();
  });

  it("maps S3Compatible to the AWS S3 Compatible label", () => {
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({ storageStrategy: "S3Compatible" })}
      />,
    );
    expect(screen.getByText("AWS S3 Compatible")).toBeInTheDocument();
  });

  it("falls back to 'Me' when there is no creator", () => {
    render(
      <StorageDetailsDrawer open onOpenChange={vi.fn()} storage={makeStorage({ createdBy: "" })} />,
    );
    expect(screen.getByText("Me")).toBeInTheDocument();
  });

  it("shows the creator name when present", () => {
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({ createdBy: "alice" })}
      />,
    );
    expect(screen.getByText("alice")).toBeInTheDocument();
  });

  it("shows the dates as d MMM yyyy, HH:mm in local time", () => {
    // Local-time inputs (no Z) so the expected text holds in any timezone.
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({
          createdDate: "2026-07-28T09:12:00",
          lastUpdatedDate: "2026-11-22T14:05:00",
        })}
      />,
    );
    expect(screen.getByText("28 Jul 2026, 09:12")).toBeInTheDocument();
    expect(screen.getByText("22 Nov 2026, 14:05")).toBeInTheDocument();
  });

  it("shows the upload and verification settings the Edit dialog changes", () => {
    render(
      <StorageDetailsDrawer
        open
        onOpenChange={vi.fn()}
        storage={makeStorage({
          uploadUrlExpirySeconds: 900,
          downloadUrlExpirySeconds: 120,
          maxFileSizeInBytes: 20 * 1024 * 1024,
          uploadCompletionRequiredFor: ["Public", "Private"],
        })}
      />,
    );
    expect(screen.getByText("Upload & verification settings")).toBeInTheDocument();
    expect(screen.getByText("Upload URL Expiry (seconds)").nextSibling).toHaveTextContent("900");
    expect(screen.getByText("Download URL Expiry (seconds)").nextSibling).toHaveTextContent("120");
    expect(screen.getByText("Maximum File Size (MB)").nextSibling).toHaveTextContent("20");
    expect(screen.getByText("Public")).toBeInTheDocument();
    expect(screen.getByText("Private")).toBeInTheDocument();
  });

  it("shows the backend defaults for a configuration that predates the settings", () => {
    render(<StorageDetailsDrawer open onOpenChange={vi.fn()} storage={makeStorage()} />);
    expect(screen.getByText("Upload URL Expiry (seconds)").nextSibling).toHaveTextContent("600");
    expect(screen.getByText("Download URL Expiry (seconds)").nextSibling).toHaveTextContent("300");
    expect(screen.getByText("Maximum File Size (MB)").nextSibling).toHaveTextContent("5");
    expect(screen.getByText("Not required")).toBeInTheDocument();
  });

  it("edits the configuration from the Edit button", async () => {
    const user = userEvent.setup();
    const onEdit = vi.fn();
    const storage = makeStorage();
    render(<StorageDetailsDrawer open onOpenChange={vi.fn()} storage={storage} onEdit={onEdit} />);
    await user.click(screen.getByRole("button", { name: "Edit" }));
    expect(onEdit).toHaveBeenCalledWith(storage);
  });

  it("offers no Edit button without an edit handler", () => {
    render(<StorageDetailsDrawer open onOpenChange={vi.fn()} storage={makeStorage()} />);
    expect(screen.queryByRole("button", { name: "Edit" })).not.toBeInTheDocument();
  });
});

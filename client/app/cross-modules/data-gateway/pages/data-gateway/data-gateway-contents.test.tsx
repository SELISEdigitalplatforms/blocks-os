import { act, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IDataGatewayConfiguration } from "@/cross-modules/data-gateway/models/data-gateway.model";

const h = vi.hoisted(() => ({
  data: undefined as IDataGatewayConfiguration | null | undefined,
  isLoading: false,
  mutateAsync: vi.fn(),
  isSavePending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  getAtomicBatchAvailability: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));
vi.mock("@/cross-modules/data-gateway/services/data-gateway.service", () => ({
  dataGatewayService: {
    configuration: { getAtomicBatchAvailability: h.getAtomicBatchAvailability },
  },
}));
vi.mock("@/cross-modules/data-gateway/hooks/use-data-gateway-configuration", async (importOriginal) => ({
  ...(await importOriginal<
    typeof import("@/cross-modules/data-gateway/hooks/use-data-gateway-configuration")
  >()),
  useGetDataGatewayConfiguration: () => ({ data: h.data, isLoading: h.isLoading }),
  useSaveDataGatewayConfiguration: () => ({
    mutateAsync: h.mutateAsync,
    isPending: h.isSavePending,
  }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

import { DataGatewayContents } from "./data-gateway-contents";

const config = (
  over: Partial<IDataGatewayConfiguration> = {},
): IDataGatewayConfiguration =>
  ({
    itemId: "id-1",
    projectKey: "project-key-1",
    projectShortKey: "proj1",
    connectionType: "Custom",
    databaseName: "project_one_db",
    isCollectionNameEditable: false,
    collectionNamePattern: "sb_{SchemaName}s",
    analyticsConfiguration: { enableAnalytics: false, enableDate: null, validTill: null },
    ...over,
  }) as IDataGatewayConfiguration;

describe("DataGatewayContents", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.data = undefined;
    h.isLoading = false;
    h.isSavePending = false;
    h.mutateAsync.mockResolvedValue({ isSuccess: true });
    h.getAtomicBatchAvailability.mockResolvedValue({ availability: "available" });
  });

  it("shows a spinner while the configuration is loading", () => {
    h.isLoading = true;
    render(<DataGatewayContents />);
    expect(screen.queryByText("Data Source")).toBeNull();
  });

  it("defaults to Blocks database when no configuration exists yet, hiding the custom fields", () => {
    h.data = undefined;
    render(<DataGatewayContents />);

    expect(screen.getByText("Blocks database")).toBeTruthy();
    expect(screen.queryByPlaceholderText("my-database")).toBeNull();
    // Blocks database is a valid selection on its own - Save starts enabled.
    expect(
      (screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement).disabled,
    ).toBe(false);
  });

  it("selects My data sources for a Custom configuration, never shows the string and hints it is saved", () => {
    h.data = config({ connectionType: "Custom", databaseName: "custom_db" });
    render(<DataGatewayContents />);

    expect(
      (screen.getByPlaceholderText("mongodb://<username>:<password>@host:27017/db") as HTMLInputElement)
        .value,
    ).toBe("");
    expect((screen.getByPlaceholderText("my-database") as HTMLInputElement).value).toBe(
      "custom_db",
    );
    expect(screen.getByText("Saved — enter a new value to replace it")).toBeTruthy();
  });

  it("selects Blocks database for a Default configuration", () => {
    h.data = config({ connectionType: "Default", databaseName: "default" });
    render(<DataGatewayContents />);

    expect(screen.queryByPlaceholderText("my-database")).toBeNull();
  });

  it("saves a brand new Blocks-managed configuration with the default sentinel", async () => {
    const user = userEvent.setup();
    h.data = undefined;
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync).toHaveBeenCalledWith({
      connectionString: "default",
      databaseName: "default",
      isCollectionNameEditable: false,
      collectionNamePattern: "sb_{SchemaName}s",
      enableAnalytics: false,
      projectKey: "tenant-1",
      updateRequest: false,
    });
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Configuration created successfully",
    });
  });

  it("requires a connection string and database name before saving a custom source", async () => {
    const user = userEvent.setup();
    h.data = undefined;
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("radio", { name: /My data sources/i }));

    expect(
      (screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement).disabled,
    ).toBe(true);
    expect(h.mutateAsync).not.toHaveBeenCalled();
  });

  it("omits the connection string when saving a Custom configuration with the field left empty", async () => {
    const user = userEvent.setup();
    h.data = config({ itemId: "dg-5", connectionType: "Custom" });
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    const payload = h.mutateAsync.mock.calls[0][0];
    expect(payload).toMatchObject({
      itemId: "dg-5",
      databaseName: "project_one_db",
      updateRequest: true,
    });
    expect(payload).not.toHaveProperty("connectionString");
    expect(payload).not.toHaveProperty("projectKey");
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Configuration updated successfully",
    });
  });

  it("replaces the saved string when a new value is typed on a Custom configuration", async () => {
    const user = userEvent.setup();
    h.data = config({ itemId: "dg-5", connectionType: "Custom" });
    render(<DataGatewayContents />);

    await user.type(
      screen.getByPlaceholderText("mongodb://<username>:<password>@host:27017/db"),
      "mongodb://new-host:27017",
    );
    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0]).toMatchObject({
      connectionString: "mongodb://new-host:27017",
      updateRequest: true,
    });
  });

  it("requires the string when switching a Default configuration to My data sources", async () => {
    const user = userEvent.setup();
    h.data = config({ connectionType: "Default", databaseName: "default" });
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("radio", { name: /My data sources/i }));
    await user.type(screen.getByPlaceholderText("my-database"), "own_db");

    expect(
      (screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement).disabled,
    ).toBe(true);

    await user.type(
      screen.getByPlaceholderText("mongodb://<username>:<password>@host:27017/db"),
      "mongodb://own:27017",
    );
    expect(
      (screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement).disabled,
    ).toBe(false);
  });

  it("sends default when a Custom configuration is switched back to Blocks database", async () => {
    const user = userEvent.setup();
    h.data = config({ itemId: "dg-5", connectionType: "Custom" });
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("radio", { name: /Blocks database/i }));
    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() => expect(h.mutateAsync).toHaveBeenCalledTimes(1));
    expect(h.mutateAsync.mock.calls[0][0]).toMatchObject({
      connectionString: "default",
      databaseName: "default",
      itemId: "dg-5",
    });
  });

  it("shows the formatted analytics enable/valid-till dates when present", () => {
    h.data = config({
      analyticsConfiguration: {
        enableAnalytics: true,
        enableDate: "2026-01-05T00:00:00.000Z",
        validTill: "2026-01-19T00:00:00.000Z",
      },
    });
    render(<DataGatewayContents />);

    expect(screen.queryAllByText("Not set").length).toBe(0);
    expect(screen.queryByText("Not set (analytics unavailable)")).toBeNull();
  });

  it("shows Not set for analytics dates that are absent", () => {
    h.data = config({ analyticsConfiguration: undefined });
    render(<DataGatewayContents />);

    expect(screen.getByText("Not set")).toBeTruthy();
    expect(screen.getByText("Not set (analytics unavailable)")).toBeTruthy();
  });

  it("surfaces a backend error when the save is unsuccessful", async () => {
    const user = userEvent.setup();
    h.mutateAsync.mockResolvedValue({
      isSuccess: false,
      errors: { itemId: "A DataGateway configuration already exists. Use update instead." },
    });
    h.data = undefined;
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: { itemId: "A DataGateway configuration already exists. Use update instead." },
      }),
    );
  });

  it("shows a generic error when the save throws", async () => {
    const user = userEvent.setup();
    h.mutateAsync.mockRejectedValue(new Error("boom"));
    h.data = undefined;
    render(<DataGatewayContents />);

    await user.click(screen.getByRole("button", { name: "Save Changes" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: "An unexpected error occurred. Please try again.",
      }),
    );
  });

  describe("all-or-nothing batch availability", () => {
    const CHECKING = "Checking whether all-or-nothing batches are available…";
    const AVAILABLE = "All-or-nothing batches: available";
    const NOT_AVAILABLE = "All-or-nothing batches: not available (not a replica set)";
    const UNKNOWN = "All-or-nothing batches: unknown (could not connect)";

    /** A call that answers only when told to. */
    const deferred = () => {
      let resolve!: (value: unknown) => void;
      let reject!: (reason: unknown) => void;
      const promise = new Promise((res, rej) => {
        resolve = res;
        reject = rej;
      });
      h.getAtomicBatchAvailability.mockReturnValueOnce(promise);
      return { resolve, reject };
    };

    const saveCustom = async (user: ReturnType<typeof userEvent.setup>) => {
      await user.click(screen.getByRole("button", { name: "Save Changes" }));
      await user.click(screen.getByRole("button", { name: "Confirm" }));
    };

    it("shows nothing before a save", () => {
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);
      expect(screen.queryByRole("status")).toBeNull();
      expect(h.getAtomicBatchAvailability).not.toHaveBeenCalled();
    });

    it("checks after a successful My data sources save: checking, then the answer, save unchanged", async () => {
      const user = userEvent.setup();
      const call = deferred();
      h.data = config({ itemId: "dg-5", connectionType: "Custom" });
      render(<DataGatewayContents />);

      await saveCustom(user);

      const line = await screen.findByRole("status");
      expect(line).toHaveTextContent(CHECKING);
      expect(line).toHaveAttribute("aria-live", "polite");
      expect(line).toHaveClass("text-xs", "text-muted-foreground");
      expect(line.querySelector("svg")).toHaveAttribute("aria-hidden", "true");
      expect(line.querySelector("svg")).toHaveClass("animate-spin");
      // The save finished as before while the check is still out: toast shown, dialog closed, one save.
      expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "Configuration updated successfully" });
      expect(screen.queryByRole("button", { name: "Confirm" })).toBeNull();
      expect(h.mutateAsync).toHaveBeenCalledTimes(1);
      expect(h.getAtomicBatchAvailability).toHaveBeenCalledTimes(1);
      expect(
        (screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement).disabled,
      ).toBe(false);

      await act(async () => call.resolve({ availability: "available" }));
      expect(screen.getByRole("status")).toHaveTextContent(AVAILABLE);
      expect(screen.getByRole("status")).toHaveClass("text-success");
      expect(h.showErrorToast).not.toHaveBeenCalled();
    });

    it.each([
      [{ availability: "not_available" }, NOT_AVAILABLE, "text-warning-800"],
      [{ availability: "unknown" }, UNKNOWN, "text-muted-foreground"],
      [{ availability: "maybe" }, UNKNOWN, "text-muted-foreground"],
      [null, UNKNOWN, "text-muted-foreground"],
    ])("shows the answer %j as one line", async (answer, text, tone) => {
      const user = userEvent.setup();
      h.getAtomicBatchAvailability.mockResolvedValue(answer);
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);

      await saveCustom(user);

      await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent(text));
      expect(screen.getAllByRole("status")).toHaveLength(1);
      expect(screen.getByRole("status")).toHaveClass(tone);
    });

    it("shows unknown when the call fails, with no toast", async () => {
      const user = userEvent.setup();
      h.getAtomicBatchAvailability.mockRejectedValue(new Error("403"));
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);

      await saveCustom(user);

      await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent(UNKNOWN));
      expect(h.showErrorToast).not.toHaveBeenCalled();
      expect(h.showSuccessToast).toHaveBeenCalledTimes(1);
    });

    it("does not check after a Blocks database save", async () => {
      const user = userEvent.setup();
      h.data = config({ connectionType: "Default", databaseName: "default" });
      render(<DataGatewayContents />);

      await saveCustom(user);

      await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
      expect(h.getAtomicBatchAvailability).not.toHaveBeenCalled();
      expect(screen.queryByRole("status")).toBeNull();
    });

    it.each([
      ["unsuccessful", () => h.mutateAsync.mockResolvedValue({ isSuccess: false, errors: { x: "y" } })],
      ["throwing", () => h.mutateAsync.mockRejectedValue(new Error("boom"))],
    ])("does not check after an %s save", async (_label, arrange) => {
      const user = userEvent.setup();
      arrange();
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);

      await saveCustom(user);

      await waitFor(() => expect(h.showErrorToast).toHaveBeenCalled());
      expect(h.getAtomicBatchAvailability).not.toHaveBeenCalled();
      expect(screen.queryByRole("status")).toBeNull();
    });

    it("clears the line on a source switch, and drops an answer that arrives after it", async () => {
      const user = userEvent.setup();
      const call = deferred();
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);

      await saveCustom(user);
      expect(await screen.findByRole("status")).toHaveTextContent(CHECKING);

      await user.click(screen.getByRole("radio", { name: /Blocks database/i }));
      expect(screen.queryByRole("status")).toBeNull();
      await user.click(screen.getByRole("radio", { name: /My data sources/i }));
      expect(screen.queryByRole("status")).toBeNull();

      await act(async () => call.resolve({ availability: "available" }));
      expect(screen.queryByRole("status")).toBeNull();
    });

    it("a new save shows checking again and only its own answer", async () => {
      const user = userEvent.setup();
      h.data = config({ connectionType: "Custom" });
      render(<DataGatewayContents />);

      h.getAtomicBatchAvailability.mockResolvedValueOnce({ availability: "not_available" });
      await saveCustom(user);
      await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent(NOT_AVAILABLE));

      const second = deferred();
      await saveCustom(user);
      await waitFor(() => expect(screen.getByRole("status")).toHaveTextContent(CHECKING));
      await act(async () => second.reject(new Error("offline")));
      expect(screen.getByRole("status")).toHaveTextContent(UNKNOWN);
      expect(h.getAtomicBatchAvailability).toHaveBeenCalledTimes(2);
    });

    it("ignores an answer that arrives after the page is gone", async () => {
      const user = userEvent.setup();
      const call = deferred();
      h.data = config({ connectionType: "Custom" });
      const { unmount } = render(<DataGatewayContents />);

      await saveCustom(user);
      await screen.findByRole("status");
      unmount();
      await act(async () => call.resolve({ availability: "available" }));
      expect(screen.queryByRole("status")).toBeNull();
    });
  });
});

import { render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { getProjectCreator } from "@/services/project-creator.service";
import { useImpersonateStore } from "@seliseblocks/genesis-os";
import { useAuthStore, useUserStore } from "@seliseblocks/genesis-os/store";
import { ProjectMetadata } from "./metadata";

const props = {
  environment: "dev",
  createdBy: "755991d9-6c90-4f12-b710-8cb896075a35",
  createdDate: "2026-10-07T17:18:39.824Z",
  lastUpdatedDate: "2026-10-08T12:30:00.000Z",
};

vi.mock("@/services/project-creator.service", () => ({ getProjectCreator: vi.fn() }));

describe("ProjectMetadata", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useUserStore.getState().resetUserStore();
    useAuthStore.getState().resetAuthStore();
    useImpersonateStore.setState({
      originalTenantId: "console-tenant",
      impersonatedTenantId: "environment-tenant",
      isImpersonated: true,
    });
    vi.mocked(getProjectCreator).mockResolvedValue({
      firstName: "Jamie",
      lastName: "Taylor",
      email: "jamie@example.com",
    });
  });

  afterEach(() => {
    useUserStore.getState().resetUserStore();
    useAuthStore.getState().resetAuthStore();
  });

  it("resolves the creator by ID and shows the environment and distinct timestamps", async () => {
    const { container } = render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(await screen.findByText("Jamie Taylor")).toBeTruthy();
    expect(getProjectCreator).toHaveBeenCalledWith(props.createdBy, "console-tenant");
    expect(screen.getByText("Branch Name")).toBeTruthy();
    expect(screen.queryByText("Environment")).toBeNull();
    expect(screen.queryByText("Development")).toBeNull();
    expect(screen.getByText("dev")).toBeTruthy();
    const times = Array.from(container.querySelectorAll("time"));
    expect(times.map((time) => time.dateTime)).toEqual([props.createdDate, props.lastUpdatedDate]);
    expect(times.every((time) => time.textContent && !time.textContent.includes("Invalid"))).toBe(
      true,
    );
    expect(screen.queryByText(props.createdBy)).toBeNull();
  });

  it("uses the shared email fallback for a creator without a profile name", async () => {
    vi.mocked(getProjectCreator).mockResolvedValue({
      email: "jamie@example.com",
    } as never);
    render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(await screen.findByText("jamie")).toBeTruthy();
  });

  it("keeps the details visible when the creator lookup fails", async () => {
    vi.mocked(getProjectCreator).mockRejectedValue(new Error("Profile unavailable"));
    render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(await screen.findByText("Unavailable")).toBeTruthy();
    expect(screen.getByText("dev")).toBeTruthy();
    expect(getProjectCreator).toHaveBeenCalledTimes(1);
  });

  it("skips an empty creator ID and handles absent or invalid dates", () => {
    const { container } = render(
      <ProjectMetadata {...props} createdBy="" createdDate="" lastUpdatedDate="invalid" />,
      { wrapper: createWrapper() },
    );
    expect(getProjectCreator).not.toHaveBeenCalled();
    expect(screen.getByText("Unavailable")).toBeTruthy();
    expect(container.querySelectorAll("time")).toHaveLength(0);
    expect(screen.getAllByText("—")).toHaveLength(2);
  });

  it("resolves the new creator when switching environments", async () => {
    const { rerender } = render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    await screen.findByText("Jamie Taylor");
    vi.mocked(getProjectCreator).mockResolvedValue({ firstName: "Alex" });
    rerender(<ProjectMetadata {...props} environment="stg" createdBy="creator-2" />);
    expect(await screen.findByText("Alex")).toBeTruthy();
    await waitFor(() => expect(screen.queryByText("Jamie Taylor")).toBeNull());
    expect(getProjectCreator).toHaveBeenLastCalledWith("creator-2", "console-tenant");
    expect(screen.getByText("stg")).toBeTruthy();
  });

  it("uses the loaded profile when the creator's ID matches, avoiding the failing API", () => {
    useUserStore
      .getState()
      .setUserDetails({ itemId: props.createdBy, firstName: "Preety", lastName: "Anjum" } as never);
    vi.mocked(getProjectCreator).mockRejectedValue(new Error("Internal Server Error"));
    render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(screen.getByText("Preety Anjum")).toBeTruthy();
    expect(getProjectCreator).not.toHaveBeenCalled();
  });

  it("matches the namespaced signed-in user ID to the creator ID", () => {
    useAuthStore
      .getState()
      .setUser({ sub: `blocks|${props.createdBy}`, name: "Preety Anjum" } as never);
    render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(screen.getByText("Preety Anjum")).toBeTruthy();
    expect(getProjectCreator).not.toHaveBeenCalled();
  });

  it("does not substitute a different user's cached name", async () => {
    useUserStore
      .getState()
      .setUserDetails({ itemId: "other-user", firstName: "Someone", lastName: "Else" } as never);
    useAuthStore.getState().setUser({ sub: "blocks|other-user", name: "Someone Else" } as never);
    render(<ProjectMetadata {...props} />, { wrapper: createWrapper() });
    expect(await screen.findByText("Jamie Taylor")).toBeTruthy();
    expect(screen.queryByText("Someone Else")).toBeNull();
    expect(getProjectCreator).toHaveBeenCalledWith(props.createdBy, "console-tenant");
  });

  it("shows the production branch as main, matching the environment cards", () => {
    render(<ProjectMetadata {...props} environment="prod" />, { wrapper: createWrapper() });
    expect(screen.getByText("main")).toBeTruthy();
    expect(screen.queryByText("prod")).toBeNull();
  });
});

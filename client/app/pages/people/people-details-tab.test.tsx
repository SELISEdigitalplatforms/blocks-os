import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { PeopleDetails } from "@/models/people";
import { PeopleDetailsTab } from "./people-details-tab";

vi.stubGlobal("matchMedia", (query: string) => ({
  matches: false,
  media: query,
  onchange: null,
  addListener: vi.fn(),
  removeListener: vi.fn(),
  addEventListener: vi.fn(),
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn(),
}));

vi.stubGlobal(
  "ResizeObserver",
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
);

describe("PeopleDetailsTab", () => {
  it("renders the profile image when one is present", () => {
    const member = {
      firstName: "Ada",
      lastName: "Lovelace",
      email: "ada@example.com",
      profileImageUrl: "https://cdn.test/ada.png",
    } as unknown as PeopleDetails;

    render(<PeopleDetailsTab member={member} />);

    const img = screen.getByAltText("Ada Lovelace profile") as HTMLImageElement;
    expect(img.getAttribute("src")).toBe("https://cdn.test/ada.png");
    expect(screen.getByText("ada@example.com")).toBeTruthy();
    expect(screen.getByText("Latest login")).toBeTruthy();
    expect(screen.queryByText("Basic information")).toBeNull();
  });

  it("renders the fallback avatar when no image is available", () => {
    const member = {
      firstName: "Grace",
      lastName: "Hopper",
      email: "grace@example.com",
      profileImageUrl: null,
    } as unknown as PeopleDetails;

    render(<PeopleDetailsTab member={member} />);

    expect(screen.queryByAltText("Profile")).toBeNull();
    expect(screen.getAllByText("grace@example.com")).toHaveLength(1);
    expect(screen.getByLabelText("Profile initials").textContent).toBe("GH");
  });

  it("shows the project membership beside the avatar without repeating the name", () => {
    const member = {
      firstName: "Ada",
      lastName: "Lovelace",
      email: "ada@example.com",
    } as unknown as PeopleDetails;

    render(<PeopleDetailsTab member={member} projectRole="Owner" />);

    expect(screen.getByText("Owner")).toBeTruthy();
    expect(screen.queryAllByText("Ada Lovelace")).toHaveLength(0);
  });

  it("shows the latest login and the account's creation date from the People row", () => {
    const member = {
      firstName: "Ada",
      lastName: "Lovelace",
      email: "ada@example.com",
      lastLoggedInTime: "2026-12-21T12:32:52Z",
      createdDate: "2025-07-03T14:18:41Z",
    } as unknown as PeopleDetails;

    render(<PeopleDetailsTab member={member} />);

    expect(screen.queryAllByText("-")).toHaveLength(0);
    expect(screen.getByText(/2026/)).toBeTruthy();
    expect(screen.getByText(/2025/)).toBeTruthy();
  });

  it("shows a dash for a member who never signed in", () => {
    const member = {
      email: "new@example.com",
      lastLoggedInTime: null,
      createdDate: "2025-07-03T14:18:41Z",
    } as unknown as PeopleDetails;

    render(<PeopleDetailsTab member={member} />);

    expect(screen.getAllByText("-")).toHaveLength(1);
    expect(screen.getByText(/2025/)).toBeTruthy();
  });

  it("says contact information is unavailable when there is no member", () => {
    render(<PeopleDetailsTab />);

    expect(screen.getByText("Contact information unavailable")).toBeTruthy();
    expect(screen.getAllByText("-")).toHaveLength(2);
  });
});

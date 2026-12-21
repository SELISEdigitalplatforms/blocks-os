import { render, screen, fireEvent } from "@testing-library/react";
import React from "react";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  isOwner: true,
  accessTabProps: {} as { isTargetOwner?: boolean },
  detailsTabProps: {} as { projectRole?: "Owner" | "Contributor"; member?: unknown },
  environmentsTabProps: {} as { member?: unknown; person?: unknown },
  navigate: vi.fn(),
  params: { id: "user-1", tenantGroupId: "tg-1" } as Record<string, string>,
  peopleOptions: [] as Array<Record<string, unknown>>,
  peopleData: undefined as unknown,
  isPeopleLoading: false,
  projects: undefined as unknown,
  isProjectLoading: false,
  getUserById: vi.fn(),
}));

vi.mock("react-router", async () => {
  const actual = await vi.importActual<typeof import("react-router")>("react-router");
  return { ...actual, useNavigate: () => h.navigate, useParams: () => h.params };
});
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedTenantGroup: "tg-1" }),
}));
vi.mock("nuqs", () => {
  const parser = { withDefault: (d: unknown) => ({ defaultValue: d }) };
  return {
    parseAsBoolean: parser,
    parseAsString: parser,
    useQueryState: (_k: string, opts: { defaultValue: unknown }) =>
      React.useState(opts.defaultValue),
  };
});
// The page must not read the IAM user: at project level the root tenant guard refuses it.
vi.mock("@blocks-idp/iam/hooks/use-user", () => ({
  useGetUserById: (...args: unknown[]) => h.getUserById(...args),
  useGetProfileUserById: (...args: unknown[]) => h.getUserById(...args),
}));
vi.mock("@/hooks/use-people", () => ({
  useGetPeople: (option: Record<string, unknown>) => {
    h.peopleOptions.push(option);
    return { data: h.peopleData, isLoading: h.isPeopleLoading };
  },
}));
vi.mock("@/hooks/use-project", () => ({
  useGetProjects: () => ({ data: h.projects, isLoading: h.isProjectLoading }),
}));
vi.mock("./people-details-tab", () => ({
  PeopleDetailsTab: (props: { projectRole?: "Owner" | "Contributor"; member?: unknown }) => {
    h.detailsTabProps = props;
    return <div data-testid="details-tab" />;
  },
}));
vi.mock("./people-environments-tab", () => ({
  PeopleEnvironmentsTab: (props: { member?: unknown; person?: unknown }) => {
    h.environmentsTabProps = props;
    return <div data-testid="environments-tab" />;
  },
}));
vi.mock("./people-access-tab", () => ({
  PeopleAccessTab: (props: { isTargetOwner: boolean }) => {
    h.accessTabProps = props;
    return <div data-testid="access-tab" />;
  },
}));
vi.mock("@/hooks/use-project-access", () => ({
  useProjectPermissions: () => ({ isOwner: h.isOwner, can: () => h.isOwner, menus: [] }),
}));

import { PersonDetailPage, findPersonRow } from "./person-detail-page";
import type { PeopleGroupedByEnvironments } from "@/models/people";

const ada = {
  userId: "user-1",
  firstName: "Ada",
  lastName: "Lovelace",
  email: "ada@example.com",
  allowResendActivation: false,
  isActive: true,
};

const renderPage = () =>
  render(
    <MemoryRouter>
      <PersonDetailPage />
    </MemoryRouter>,
  );

describe("PersonDetailPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    // Mutated by individual tests, so they have to be reset or the next test inherits the
    // previous one's viewer.
    h.isOwner = true;
    h.accessTabProps = {};
    h.detailsTabProps = {};
    h.environmentsTabProps = {};
    h.params = { id: "user-1", tenantGroupId: "tg-1" };
    h.peopleOptions = [];
    h.peopleData = {
      peoples: [{ peopleDetails: ada, sharedEnviroments: [] }],
      isOwner: true,
    };
    h.isPeopleLoading = false;
    h.projects = [];
    h.isProjectLoading = false;
  });

  it("asks People/Gets for this member only and never reads the IAM user", () => {
    renderPage();
    expect(h.peopleOptions.length).toBeGreaterThan(0);
    for (const option of h.peopleOptions) {
      expect(option).toMatchObject({ userId: "user-1", filter: "", enabled: true });
    }
    expect(h.getUserById).not.toHaveBeenCalled();
  });

  it("renders the person's full name from the People row and passes it to both cards", () => {
    renderPage();
    expect(screen.getByRole("heading", { name: "Ada Lovelace" })).toBeTruthy();
    expect(h.detailsTabProps.member).toEqual(ada);
    expect(h.environmentsTabProps.member).toEqual(ada);
  });

  it("falls back to the email's local part when the member has no name yet", () => {
    h.peopleData = {
      peoples: [
        {
          peopleDetails: {
            userId: "user-1",
            email: "new.joiner@example.com",
            firstName: null,
            lastName: null,
          },
          sharedEnviroments: [],
        },
      ],
      isOwner: true,
    };
    renderPage();
    expect(screen.getByRole("heading", { name: "new.joiner" })).toBeTruthy();
  });

  it("shows a loading skeleton while the People row is loading", () => {
    h.isPeopleLoading = true;
    h.peopleData = undefined;
    const { container } = renderPage();
    expect(container.querySelector("[class*='h-8']")).toBeTruthy();
    expect(screen.queryByText("Ada Lovelace")).toBeNull();
  });

  it("shows the pending invite badge when an unconfirmed invitation exists", () => {
    h.peopleData = {
      peoples: [
        {
          peopleDetails: ada,
          sharedEnviroments: [{ isInvitationConfirmed: false, isCreator: false }],
        },
      ],
      isOwner: true,
    };
    renderPage();
    expect(screen.getByText("Pending Invite")).toBeTruthy();
  });

  it("treats an id the group does not hold like a failed lookup", () => {
    h.peopleData = { peoples: [], isOwner: true };
    renderPage();
    expect(screen.getByTestId("details-tab")).toBeTruthy();
    expect(h.detailsTabProps.member).toBeUndefined();
    expect(h.environmentsTabProps.member).toBeUndefined();
    expect(screen.queryByText("Inactive")).toBeNull();
  });

  it("never shows another person's row as this member", () => {
    // A row with a different id must not stand in for the requested one.
    h.peopleData = {
      peoples: [{ peopleDetails: { ...ada, userId: "someone-else" }, sharedEnviroments: [] }],
      isOwner: true,
    };
    renderPage();
    expect(screen.queryByText("Ada Lovelace")).toBeNull();
    expect(h.detailsTabProps.member).toBeUndefined();
  });

  it("shows the inactive badge for a member who has not activated the account", () => {
    h.peopleData = {
      peoples: [{ peopleDetails: { ...ada, allowResendActivation: true }, sharedEnviroments: [] }],
      isOwner: true,
    };
    renderPage();
    expect(screen.getByText("Inactive")).toBeTruthy();
  });

  it("shows the inactive badge for a deactivated member", () => {
    h.peopleData = {
      peoples: [{ peopleDetails: { ...ada, isActive: false }, sharedEnviroments: [] }],
      isOwner: true,
    };
    renderPage();
    expect(screen.getByText("Inactive")).toBeTruthy();
  });

  it("shows no inactive badge for an active member", () => {
    renderPage();
    expect(screen.queryByText("Inactive")).toBeNull();
  });

  it("shows details, environments and access on one page", () => {
    // The three former tabs held six fields, a few chips and a checkbox list between them,
    // so they are stacked rather than hidden behind a tab strip.
    renderPage();
    expect(screen.getByTestId("details-tab")).toBeTruthy();
    expect(screen.getByTestId("environments-tab")).toBeTruthy();
    expect(screen.getByTestId("access-tab")).toBeTruthy();
  });

  it("hides the access card from a contributor", () => {
    // Only an owner may read or write another member's grants.
    h.isOwner = false;
    renderPage();
    expect(screen.queryByTestId("access-tab")).toBeNull();
  });

  it("shows owner standing and hides access when the person holds a creator row", () => {
    // `role` is newer than the rows, so an owner must still be recognised from the rows alone.
    h.peopleData = {
      peoples: [
        {
          peopleDetails: ada,
          sharedEnviroments: [{ isCreator: true, isInvitationConfirmed: true }],
        },
      ],
      isOwner: true,
    };
    renderPage();
    expect(h.detailsTabProps.projectRole).toBe("Owner");
    expect(screen.queryByTestId("access-tab")).toBeNull();
  });

  it("shows an owner role and hides project access when the API identifies the person as an owner", () => {
    // The owner's own row: the email search used before missed it and read the owner as a
    // contributor. The id filter finds it.
    h.peopleData = {
      peoples: [
        {
          peopleDetails: ada,
          role: "owner",
          sharedEnviroments: [{ enviroment: "dev", isCreator: true, isInvitationConfirmed: true }],
        },
      ],
      isOwner: true,
    };

    renderPage();

    expect(h.detailsTabProps.projectRole).toBe("Owner");
    expect(screen.queryByTestId("access-tab")).toBeNull();
  });

  it("navigates back through the history when the back button is clicked", () => {
    renderPage();
    // The back button is the icon-only ghost button (no text label).
    const backButton = screen
      .getAllByRole("button")
      .find((b) => (b.textContent ?? "").trim() === "" && b.querySelector("svg"));
    fireEvent.click(backButton as HTMLElement);
    expect(h.navigate).toHaveBeenCalledWith(-1);
  });
});

describe("findPersonRow", () => {
  const rows = [
    { peopleDetails: { userId: "A-1" } },
    { peopleDetails: { userId: "b-2" } },
  ] as unknown as PeopleGroupedByEnvironments[];

  it("matches the route id case-insensitively", () => {
    expect(findPersonRow(rows, "a-1")).toBe(rows[0]);
  });

  it("returns nothing for an id it does not hold, even when one row is left", () => {
    expect(findPersonRow([rows[1]], "a-1")).toBeUndefined();
    expect(findPersonRow(rows, "")).toBeUndefined();
    expect(findPersonRow(undefined, "a-1")).toBeUndefined();
  });
});

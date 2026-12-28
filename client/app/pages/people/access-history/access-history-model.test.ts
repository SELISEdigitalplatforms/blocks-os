import { describe, expect, it } from "vitest";
import type {
  IAccessHistoryEntry,
  IProjectFeature,
} from "@blocks-identifier/models/project-access.model";
import { describeEntry, type DetailBlock } from "./access-history-model";

const FEATURES: IProjectFeature[] = [
  {
    id: "secrets",
    label: "Secret",
    rootOnly: false,
    operations: [
      { id: "view", label: "View secrets" },
      { id: "reveal", label: "Reveal value", warn: "Shows the secret in plain text" },
      { id: "rotate", label: "Rotate" },
    ],
  },
  {
    id: "email-management",
    label: "Email Management",
    rootOnly: false,
    operations: [
      { id: "view", label: "View templates" },
      { id: "mailbox", label: "Read mailbox", warn: "Opens sent and received emails" },
      { id: "manage", label: "Edit templates" },
      {
        id: "send-any",
        label: "Send to any address",
        warn: "Can email people outside this project",
      },
    ],
  },
  {
    id: "logs",
    label: "Logs",
    rootOnly: false,
    operations: [
      { id: "view", label: "View logs", warn: "Logs can contain personal or secret data" },
    ],
  },
  {
    id: "data-gateway",
    label: "Data Gateway",
    rootOnly: false,
    operations: [
      { id: "view", label: "View schemas" },
      { id: "delete", label: "Delete schemas", warn: "Removes the schema" },
    ],
  },
];

const MIRA = { userId: "u-mira", name: "Mira Castellan", email: "mira@example.com" };

const entry = (overrides: Partial<IAccessHistoryEntry> = {}): IAccessHistoryEntry => ({
  itemId: "e-1",
  kind: "AccessChanged",
  createdDate: "2026-12-28T09:42:00Z",
  person: { userId: "u-tomas", name: "Tomas Reyes", email: "tomas@example.com", inProject: true },
  changedBy: MIRA,
  environments: [],
  project: null,
  sensitive: false,
  alreadyMember: false,
  stillMember: false,
  ...overrides,
});

const staging = (before: string[] | null, after: string[] | null) => ({
  tenantId: "t-stg",
  name: "stg",
  before,
  after,
});

const menuBlocks = (details: DetailBlock[]) =>
  details.flatMap((block) => (block.kind === "menu" ? [block.diff] : []));

describe("describeEntry, the texts of one history entry (SPEC38 §4)", () => {
  it("E1: one menu with two added actions, their warnings in the details", () => {
    const view = describeEntry(
      entry({
        sensitive: true,
        environments: [
          staging(
            ["email-management::view"],
            ["email-management::view", "email-management::mailbox", "email-management::send-any"],
          ),
        ],
      }),
      FEATURES,
    );
    expect(view.title).toBe("Access changed");
    expect(view.line).toBe("Email Management: 2 actions added");
    expect(view.environments).toEqual(["Staging"]);
    expect(view.changedBy).toBe("Mira Castellan");
    const [diff] = menuBlocks(view.details);
    expect(diff.heading).toBe("Email Management in Staging");
    expect(diff.added).toEqual(["Read mailbox", "Send to any address"]);
    expect(diff.warnings).toEqual([
      "Read mailbox: Opens sent and received emails",
      "Send to any address: Can email people outside this project",
    ]);
  });

  it("E3: a removed action, and 'changed' when a menu gains and loses", () => {
    expect(
      describeEntry(
        entry({ environments: [staging(["secrets::view", "secrets::reveal"], ["secrets::view"])] }),
        FEATURES,
      ).line,
    ).toBe("Secret: 1 action removed");
    expect(
      describeEntry(
        entry({
          environments: [
            staging(["secrets::view", "secrets::reveal"], ["secrets::view", "secrets::rotate"]),
          ],
        }),
        FEATURES,
      ).line,
    ).toBe("Secret: 2 actions changed");
  });

  it("E4: an environment became Full", () => {
    const view = describeEntry(
      entry({ environments: [staging(["secrets::view"], ["*"])] }),
      FEATURES,
    );
    expect(view.line).toBe("Full access given");
    expect(view.details).toEqual([
      {
        kind: "full",
        heading: "Staging",
        text: "Full access, also to menus added later",
        note: "Includes every sensitive action, such as reading secret values, the mailbox and logs",
      },
    ]);
  });

  it("E5: from Full to a list counts only what was taken away", () => {
    const all = FEATURES.flatMap((feature) =>
      feature.operations.map((op) => `${feature.id}::${op.id}`),
    );
    const view = describeEntry(
      entry({
        environments: [
          staging(
            ["*"],
            all.filter((grant) => grant !== "data-gateway::delete"),
          ),
        ],
      }),
      FEATURES,
    );
    expect(view.line).toBe("Data Gateway: 1 action removed");
  });

  it("E7: three menus changed, project menus 'in the whole project'", () => {
    const view = describeEntry(
      entry({
        environments: [
          staging(["secrets::view"], ["secrets::view", "secrets::rotate", "logs::view"]),
        ],
        project: { before: [], after: ["people::view"] },
      }),
      FEATURES,
    );
    expect(view.line).toBe("3 menus changed");
    expect(view.environments).toEqual(["Staging"]);
    expect(menuBlocks(view.details).map((diff) => diff.heading)).toEqual([
      "Secret in Staging",
      "Logs in Staging",
      "People in the whole project",
    ]);
  });

  it("a change of project menus only names the whole project", () => {
    const view = describeEntry(
      entry({ project: { before: ["people::view"], after: ["people::view", "people::invite"] } }),
      FEATURES,
    );
    expect(view.environments).toEqual(["Whole project"]);
    expect(view.line).toBe("People: 1 action added");
    expect(menuBlocks(view.details)[0].added).toEqual(["Invite people"]);
  });

  it("C12: an operation no longer in the list keeps its id, and an unreadable list still shows the entry", () => {
    const view = describeEntry(
      entry({ environments: [staging([], ["old-menu::frob"])] }),
      FEATURES,
    );
    expect(view.line).toBe("old-menu: 1 action added");
    expect(menuBlocks(view.details)[0].added).toEqual(["frob"]);
    const withoutList = describeEntry(
      entry({ environments: [staging([], ["secrets::reveal"])] }),
      [],
    );
    expect(menuBlocks(withoutList.details)[0].added).toEqual(["Reveal value"]);
    expect(menuBlocks(withoutList.details)[0].warnings).toEqual([]);
  });

  it("Invited: 'Starts with no menus' when the new rows hold an empty list (H3, E9)", () => {
    expect(
      describeEntry(entry({ kind: "Invited", environments: [staging(null, [])] }), FEATURES),
    ).toMatchObject({ title: "Invited", line: "Starts with no menus", details: [] });
    expect(
      describeEntry(
        entry({ kind: "Invited", alreadyMember: true, environments: [staging(null, null)] }),
        FEATURES,
      ),
    ).toMatchObject({ title: "Added to an environment", line: null });
  });

  it("Joined: the access chosen before applies when a confirmed row holds some (H4)", () => {
    expect(
      describeEntry(
        entry({ kind: "Joined", environments: [staging(["secrets::view"], ["secrets::view"])] }),
        FEATURES,
      ),
    ).toMatchObject({
      title: "Accepted the invitation",
      line: "Access chosen before this now applies",
    });
    expect(
      describeEntry(entry({ kind: "Joined", environments: [staging([], [])] }), FEATURES).line,
    ).toBeNull();
  });

  it("Removed: from the project with what they had, or from an environment (H5, E11)", () => {
    const gone = describeEntry(
      entry({
        kind: "Removed",
        person: { userId: "u-tomas", email: "tomas@example.com", inProject: false },
        environments: [staging(["*"], null)],
      }),
      FEATURES,
    );
    expect(gone).toMatchObject({ title: "Removed from the project", line: "Lost all access" });
    expect(gone.person).toBe("tomas@example.com");
    expect(gone.details).toEqual([{ kind: "full", heading: "Staging", text: "Full access" }]);

    const partly = describeEntry(
      entry({
        kind: "Removed",
        stillMember: true,
        environments: [staging(["secrets::view"], null)],
      }),
      FEATURES,
    );
    expect(partly).toMatchObject({ title: "Removed from an environment", line: null });
    expect(menuBlocks(partly.details)[0].removed).toEqual(["View secrets"]);
  });

  it("OwnershipTransferred: all environments, and who keeps full access (H6, E12)", () => {
    const view = describeEntry(entry({ kind: "OwnershipTransferred" }), FEATURES);
    expect(view).toMatchObject({
      title: "Became the owner",
      line: "Mira Castellan keeps full access as a member",
      environments: ["All environments"],
    });
  });

  it("C11: 'Unknown' when nobody was recorded as the one who made the change", () => {
    const view = describeEntry(entry({ kind: "OwnershipTransferred", changedBy: null }), FEATURES);
    expect(view.changedBy).toBe("Unknown");
    expect(view.line).toBe("Unknown keeps full access as a member");
  });

  it("an unknown kind shows its name", () => {
    expect(describeEntry(entry({ kind: "Later" }), FEATURES).title).toBe("Later");
  });

  it("C12: an entry from Full shows no actions while the list cannot be read, not wrong ones", () => {
    const view = describeEntry(
      entry({ environments: [staging(["*"], ["secrets::view", "secrets::rotate"])] }),
      [],
    );
    expect(view.title).toBe("Access changed");
    expect(view.line).toBeNull();
    expect(view.details).toEqual([]);
    expect(view.environments).toEqual(["Staging"]);
  });
});

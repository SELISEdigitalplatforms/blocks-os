/**
 * Pages that need one of a few operations beyond the menu itself (SPEC38 §6.5): the page of one
 * mail and the page of one user. It is about pages, not about which actions are sensitive.
 *
 * Paths are relative to `/app/{environment}/` and compared by whole segments, as in
 * `page-features.ts`. A page that is not listed needs only its menu.
 */
export interface PageOperations {
  feature: string;
  /** Any one of them opens the page. */
  operations: readonly string[];
  /** `os.shared` key of the name the page without access shows. */
  nameKey: string;
}

/** Actions on a single user are on the user's page and need its data (D7). */
export const USER_DETAIL_OPERATIONS = ["details", "edit", "roles", "status", "reset", "revoke"];

const PAGE_OPERATIONS: ReadonlyArray<readonly [string, PageOperations]> = [
  [
    "email-management/usage",
    { feature: "email-management", operations: ["mailbox"], nameKey: "FEATURE_ACCESS.MAILBOX" },
  ],
  [
    "iam/user-detail",
    {
      feature: "users",
      operations: USER_DETAIL_OPERATIONS,
      nameKey: "FEATURE_ACCESS.USER_DETAILS",
    },
  ],
];

const segments = (path: string) => path.split("/").filter(Boolean);

/** The operations a page needs, by its path relative to the environment, or null. */
export const operationsForPage = (relativePath: string): PageOperations | null => {
  const path = segments(relativePath);
  const match = PAGE_OPERATIONS.find(([prefix]) => {
    const parts = segments(prefix);
    return parts.length <= path.length && parts.every((part, index) => path[index] === part);
  });
  return match?.[1] ?? null;
};

/** Whether `can` allows a page of this table. */
export const canOpenPage = (
  rule: PageOperations,
  can: (feature: string, operation?: string) => boolean,
) => rule.operations.some((operation) => can(rule.feature, operation));

/** Whether a member may open a user's page from a list of users (H14, C15). */
export const canOpenUserDetails = (can: (feature: string, operation?: string) => boolean) =>
  USER_DETAIL_OPERATIONS.some((operation) => can("users", operation));

/**
 * The props of a list row that opens a page: a button with a focus stop, Enter and Space, or
 * nothing at all when the page may not be opened (no link, no focus stop).
 */
export const openableRowProps = (opens: boolean, open: () => void) =>
  opens
    ? {
        role: "button" as const,
        tabIndex: 0,
        onClick: open,
        onKeyDown: (event: { key: string }) => {
          if (event.key === "Enter" || event.key === " ") open();
        },
      }
    : {};

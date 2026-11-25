import { render as rtlRender, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactElement } from "react";
import userEvent from "@testing-library/user-event";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";

// Radix Select / Popover rely on pointer-capture and scrollIntoView APIs jsdom lacks.
beforeAll(() => {
  Element.prototype.hasPointerCapture ??= vi.fn(() => false) as never;
  Element.prototype.setPointerCapture ??= vi.fn() as never;
  Element.prototype.releasePointerCapture ??= vi.fn() as never;
  Element.prototype.scrollIntoView ??= vi.fn() as never;
});

const onStage = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
  HttpClient: class {},
}));
vi.mock("@blocks-idp/iam/services/role.service", () => ({
  roleService: { getRoles: vi.fn(async () => ({ data: [], totalCount: 0, errors: null })) },
}));
vi.mock("@blocks-idp/iam/services/user.service", () => ({
  userService: {
    getUsers: vi.fn(async () => ({ data: [], totalCount: 0, errors: null })),
    getUserById: vi.fn(async () => ({ data: undefined, errors: null })),
  },
}));

const getReferenceTargets = vi.fn();
vi.mock("@/modules/data/data-gateway/services/configuration.service", async () => {
  const actual = await vi.importActual<typeof import("@/modules/data/data-gateway/services/configuration.service")>(
    "@/modules/data/data-gateway/services/configuration.service",
  );
  return {
    ...actual,
    configurationService: new Proxy(actual.configurationService, {
      get: (target, prop, receiver) =>
        prop === "getReferenceTargets" ? getReferenceTargets : Reflect.get(target, prop, receiver),
    }),
  };
});

import { RuleSetForm } from "@/modules/data/data-gateway/components/schema-access-control/rule-set-form";

const render = (ui: ReactElement) =>
  rtlRender(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })}>
      {ui}
    </QueryClientProvider>,
  );

const field = (name: string) => ({ name, type: "String", isArray: false });

/** The first page the editor holds: 50 Entities, as the server caps each group (ReferenceTargetsPerGroup). */
const FIRST_PAGE: PolicyReferenceTargetSchema[] = Array.from({ length: 50 }, (_, i) => ({
  schemaName: `Entity${String(i).padStart(2, "0")}`,
  isSystemEntity: false,
  fields: [field("Code")],
}));

const ZETA: PolicyReferenceTargetSchema = { schemaName: "ZetaDepartment", isSystemEntity: false, fields: [field("Code")] };

const lookupRule = {
  leftSource: 1,
  leftOperand: "title",
  operator: 15,
  rightSource: 2,
  rightOperand: "",
  rightOperands: [],
  staticValue: null,
  reference: { schemaName: "Entity00", fieldName: "ItemId" },
};

const editing = {
  itemId: "policy-1",
  policyName: "Lookup set",
  policyDescription: "",
  fieldNames: [],
  priority: 1,
  isAllowPolicy: true,
  ruleGroup: { logicalOperator: 0, rules: [lookupRule], nestedGroups: [] },
} as unknown as Parameters<typeof RuleSetForm>[0]["editingPolicy"];

const props = {
  schemaFields: [field("title")],
  schemaName: "Products",
  schemaId: "schema-1",
  operation: 0,
  fieldNames: [],
  level: "row" as const,
  onStage,
  referenceSchemas: FIRST_PAGE,
  crossSchemaAccessLevel: "TenantSchemas" as const,
  editingPolicy: editing,
};

beforeEach(() => {
  vi.clearAllMocks();
  getReferenceTargets.mockImplementation(async (keyword: string) => ({
    data: { entities: keyword && "zetadepartment".includes(keyword.toLowerCase()) ? [ZETA] : [], systemEntities: [] },
  }));
});

describe("RuleSetForm: the lookup's target picker searches the server", () => {
  it("finds a schema beyond the first 50 by what is typed, debounced", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(<RuleSetForm {...props} />);

    await user.click(screen.getByRole("combobox", { name: "Target schema" }));
    const listbox = await screen.findByRole("listbox");
    expect(within(listbox).queryByRole("option", { name: "ZetaDepartment" })).not.toBeInTheDocument();
    expect(getReferenceTargets).not.toHaveBeenCalled();

    await user.type(screen.getByPlaceholderText("Search names and descriptions"), "zeta");
    await waitFor(() => expect(getReferenceTargets).toHaveBeenCalledWith("zeta", undefined));
    // Debounced: one search for the whole word, not one per letter.
    expect(getReferenceTargets.mock.calls.map(([keyword]) => keyword)).toEqual(["zeta"]);

    await user.click(await screen.findByRole("option", { name: "ZetaDepartment" }));
    expect(screen.getByRole("combobox", { name: "Target schema" })).toHaveTextContent("ZetaDepartment");
  });
});

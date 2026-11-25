import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

const formProps = vi.fn();
const schemas = [{ schemaName: "Employee", isSystemEntity: false, fields: [] }];

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useGetPolicyData: () => ({ data: { isSuccess: true, data: [] }, refetch: vi.fn(), isPending: false, isFetching: false }),
  useSetRowColumnPermission: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useCreatePolicy: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useUpdatePolicy: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useCrossSchemaAccessOptions: () => ({ level: "TenantSchemas", schemas }),
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));
vi.mock("@/modules/data/data-gateway/components/schema-access-control/rule-set-form", () => ({
  RuleSetForm: (props: Record<string, unknown>) => {
    formProps(props);
    return <div data-testid="rule-set-form" />;
  },
}));

import { SchemaAccessControlView } from "@/modules/data/data-gateway/components/schema-access-control/schema-access-control-view";

describe("SchemaAccessControlView: Another schema options", () => {
  it("hands the form the level and targets, as a tenant schema's policy (system schemas never reach this page)", async () => {
    const user = userEvent.setup();
    render(
      <SchemaAccessControlView
        schemaFields={[]}
        schemaName="Products"
        schemaId="schema-1"
        level="row"
        operation={0}
        fieldNames={[]}
        defaultAccessLevel={3}
      />,
    );

    await user.click(screen.getByRole("button", { name: /Start from an empty rule set/ }));
    expect(screen.getByTestId("rule-set-form")).toBeInTheDocument();
    expect(formProps).toHaveBeenLastCalledWith(
      expect.objectContaining({ crossSchemaAccessLevel: "TenantSchemas", referenceSchemas: schemas, isSystemSchema: false }),
    );
  });
});

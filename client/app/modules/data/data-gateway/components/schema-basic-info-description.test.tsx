import { render as rtlRender, screen } from "@testing-library/react";
import type { ReactElement } from "react";
import { describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

/** The schema's description in its header (validation and access rules plan, section 7). */

vi.mock("@/modules/data/data-gateway/components/schema-access-control-drawer", () => ({ default: ({ trigger }: { trigger: React.ReactNode }) => <div>{trigger}</div> }));
const indexes = { data: { data: { indexes: [] } } };
vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useDeleteSchema: () => ({ isPending: false, mutateAsync: vi.fn() }),
  useSchemaIndexes: () => indexes,
  usePendingSchemaIds: () => new Set(),
  isSchemaNotFound: () => false,
  removeSchemaDetails: vi.fn(),
  refreshSchemaLists: vi.fn(),
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")), useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }) }));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn(), showErrorToast: vi.fn() }));

import { SchemaBasicInfo } from "@/modules/data/data-gateway/components/schema-basic-info";

// The delete handler reads the query client.
const render = (ui: ReactElement) => rtlRender(ui, { wrapper: createWrapper() });

type Props = Parameters<typeof SchemaBasicInfo>[0];
const props = (overrides: Partial<Props>) =>
  ({ id: "s1", schemaName: "Customer", schemaType: 1, fields: [], readAccessLevel: 2, writeAccessLevel: 1, editAccessLevel: 3, deleteAccessLevel: 0, schemaReferences: [], ...overrides }) as Props;

describe("SchemaBasicInfo: description", () => {
  it("shows the description under the name, as plain text", () => {
    render(<SchemaBasicInfo {...props({ description: "<b>Companies</b> we sell to" })} />);
    expect(screen.getByText("<b>Companies</b> we sell to")).toBeInTheDocument();
  });

  it("shows nothing extra without one", () => {
    const { container } = render(<SchemaBasicInfo {...props({})} />);
    expect(container.textContent).not.toContain("undefined");
  });
});

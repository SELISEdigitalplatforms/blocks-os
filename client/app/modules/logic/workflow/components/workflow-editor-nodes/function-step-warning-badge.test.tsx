import { describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { ReadonlyDetailsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/readonly-details-field";
import type { FieldSchema } from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";

const warning = vi.hoisted(() => ({ text: "" }));
vi.mock("@/modules/logic/workflow/hooks/use-function-step-warnings", () => ({
  useFunctionStepWarning: () => warning.text,
}));

import { FunctionStepWarningBadge } from "@/modules/logic/workflow/components/workflow-editor-nodes/function-step-warning-badge";

const NEEDS_USER = "This function is Private: the call needs a signed-in user's token.";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };

describe("function step warnings on screen", () => {
  it("marks a function step on the canvas with its warning", () => {
    warning.text = NEEDS_USER;
    renderWithProviders(<FunctionStepWarningBadge nodeId="n1" />);

    expect(screen.getByRole("button", { name: NEEDS_USER })).toBeTruthy();
  });

  it("shows no mark when there is nothing to warn about", () => {
    warning.text = "";
    const { container } = renderWithProviders(<FunctionStepWarningBadge nodeId="n1" />);

    expect(container.querySelector("button")).toBeNull();
  });

  it("shows a warning-tone message in the step form as an alert", async () => {
    const field: FieldSchema = {
      id: "functionWarnings",
      key: "functionWarnings",
      type: "readonly-details",
      transient: true,
      details: () => Promise.resolve({ fields: [], message: NEEDS_USER, tone: "warning" }),
    };
    renderWithProviders(<ReadonlyDetailsField field={field} value={undefined} onChange={vi.fn()} data={{}} config={cfg} />);

    expect((await screen.findByRole("alert")).textContent).toContain(NEEDS_USER);
  });
});

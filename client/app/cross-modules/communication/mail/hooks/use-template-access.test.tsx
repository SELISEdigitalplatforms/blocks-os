import type { ReactNode } from "react";
import { renderHook } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { useTemplateAccess } from "./use-template-access";

const accessFor = (grants: string[]) =>
  renderHook(() => useTemplateAccess(), {
    wrapper: ({ children }: { children: ReactNode }) => (
      <WithGrants grants={grants}>{children}</WithGrants>
    ),
  }).result.current;

describe("useTemplateAccess (SPEC37 Appendix B)", () => {
  it("view only: neither save nor delete", () => {
    expect(accessFor(["email-management::view"])).toEqual({ canSave: false, canDelete: false });
  });

  it.each([["email-management::manage"], ["email::manage"], ["iam-settings::manage"]])(
    "%s may save a template",
    (grant) => {
      expect(accessFor([grant])).toEqual({ canSave: true, canDelete: false });
    },
  );

  it.each([["email-management::delete"], ["email::delete"]])("%s may delete one", (grant) => {
    expect(accessFor([grant])).toEqual({ canSave: false, canDelete: true });
  });

  it("outside an environment everything is offered", () => {
    expect(renderHook(() => useTemplateAccess()).result.current).toEqual({
      canSave: true,
      canDelete: true,
    });
  });
});

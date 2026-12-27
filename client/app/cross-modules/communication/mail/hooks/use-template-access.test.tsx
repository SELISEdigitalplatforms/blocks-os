import type { ReactNode } from "react";
import { renderHook } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { accessFromGrants } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";
import { memberAccess, WithGrants } from "@/test-utils/test-providers/feature-access";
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

  it("email-management::delete may delete one", () => {
    expect(accessFor(["email-management::delete"])).toEqual({ canSave: false, canDelete: true });
  });

  it("email::delete alone offers no Delete: the server's list asks for email-management::delete", () => {
    expect(accessFor(["email::delete"])).toEqual({ canSave: false, canDelete: false });
  });

  it("the owner may save and delete", () => {
    const owner = { ...memberAccess([]), isOwner: true, ...accessFromGrants([], true) };
    expect(
      renderHook(() => useTemplateAccess(), {
        wrapper: ({ children }: { children: ReactNode }) => (
          <FeatureAccessContext.Provider value={owner}>{children}</FeatureAccessContext.Provider>
        ),
      }).result.current,
    ).toEqual({ canSave: true, canDelete: true });
  });

  it("outside an environment everything is offered", () => {
    expect(renderHook(() => useTemplateAccess()).result.current).toEqual({
      canSave: true,
      canDelete: true,
    });
  });
});

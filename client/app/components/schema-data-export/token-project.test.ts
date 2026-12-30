import { afterEach, describe, expect, it } from "vitest";
import { useImpersonateStore, useProjectStore } from "@seliseblocks/genesis-os";
import {
  currentTokenProject,
  projectNameOf,
  tokenProjectOf,
} from "@/components/schema-data-export/token-project";

type ImpersonateState = ReturnType<typeof useImpersonateStore.getState>;
type ProjectState = ReturnType<typeof useProjectStore.getState>;

const impersonation = (overrides: Partial<ImpersonateState>) =>
  ({
    isInitialized: true,
    isImpersonated: true,
    impersonatedTenantId: "p1",
    originalTenantId: "root",
    detachedReason: null,
    ...overrides,
  }) as ImpersonateState;

describe("tokenProjectOf", () => {
  it("is the impersonated project while impersonating", () => {
    expect(tokenProjectOf(impersonation({}))).toBe("p1");
  });

  it("is the original tenant outside any project", () => {
    expect(tokenProjectOf(impersonation({ isImpersonated: false }))).toBe("root");
  });

  it("is unknown before the impersonation state is initialized (C10)", () => {
    expect(tokenProjectOf(impersonation({ isInitialized: false }))).toBeNull();
  });

  it("is unknown without a tenant id", () => {
    expect(tokenProjectOf(impersonation({ impersonatedTenantId: null }))).toBeNull();
  });

  it("is unknown in a window whose session moved elsewhere (C9)", () => {
    expect(tokenProjectOf(impersonation({ detachedReason: "another-project" }))).toBeNull();
    expect(tokenProjectOf(impersonation({ detachedReason: "console" }))).toBeNull();
  });

  it("reads the live genesis-os store", () => {
    useImpersonateStore.setState(impersonation({ impersonatedTenantId: "p9" }));
    expect(currentTokenProject()).toBe("p9");
  });
});

describe("projectNameOf", () => {
  afterEach(() =>
    useProjectStore.setState({ selectedProject: null, projects: [] } as Partial<ProjectState>),
  );

  const project = (tenantId: string, name: string) =>
    ({ tenantId, name }) as ProjectState["projects"][number];

  it("uses the selected project's name when it is that project", () => {
    useProjectStore.setState({
      selectedProject: project("p1", "Shop"),
      projects: [project("p1", "Listed")],
    });
    expect(projectNameOf("p1")).toBe("Shop");
  });

  it("falls back to the project list, then to the key", () => {
    useProjectStore.setState({
      selectedProject: project("p2", "Other"),
      projects: [project("p1", "Listed")],
    });
    expect(projectNameOf("p1")).toBe("Listed");
    expect(projectNameOf("p3")).toBe("p3");
  });
});

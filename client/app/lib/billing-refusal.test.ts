import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useProjectStore } from "@seliseblocks/genesis-os";
import {
  currentProjectId,
  subscriptionUsagePath,
  isBillingRefusal,
  openSubscriptionUsage,
  setBillingUpgradeNavigator,
  SUBSCRIPTION_USAGE_PATH,
} from "./billing-refusal";

describe("isBillingRefusal", () => {
  it("is true for billing's message under errors.billing", () => {
    expect(isBillingRefusal({ billing: "Your plan allows 1 environment. Upgrade to Starter for more." })).toBe(true);
  });

  it("is false for other errors, a blank message, or no object at all", () => {
    expect(isBillingRefusal({ name: "taken" })).toBe(false);
    expect(isBillingRefusal({ billing: "  " })).toBe(false);
    expect(isBillingRefusal({ billing: { code: "billing_denied" } })).toBe(false);
    expect(isBillingRefusal(["Your plan does not allow this operation."])).toBe(false);
    expect(isBillingRefusal("billing")).toBe(false);
    expect(isBillingRefusal(null)).toBe(false);
    expect(isBillingRefusal(undefined)).toBe(false);
  });
});

describe("subscriptionUsagePath", () => {
  beforeEach(() => useProjectStore.setState({ selectedTenantGroup: null, selectedProject: null, projects: [] }));

  it("is the page of the project in the URL", () => {
    expect(subscriptionUsagePath("/app/project/group-1/environments")).toBe("/app/project/group-1/subscription-usage");
    expect(currentProjectId("/app/project/group-1")).toBe("group-1");
  });

  it("is the selected project's page off a project page", () => {
    useProjectStore.setState({ selectedTenantGroup: "group-2" });
    expect(subscriptionUsagePath("/app/console")).toBe("/app/project/group-2/subscription-usage");
    expect(subscriptionUsagePath("/app/project/subscription-usage")).toBe("/app/project/group-2/subscription-usage");
  });

  it("is the user's only project's page when nothing is selected", () => {
    useProjectStore.setState({
      projects: [
        { tenantGroupId: "group-4", tenantId: "D1" },
        { tenantGroupId: "group-4", tenantId: "P1" },
      ] as never,
    });
    expect(subscriptionUsagePath("/app/console")).toBe("/app/project/group-4/subscription-usage");
    useProjectStore.setState({ projects: [{ tenantGroupId: "group-4" }, { tenantGroupId: "group-5" }] as never });
    expect(subscriptionUsagePath("/app/console")).toBe(SUBSCRIPTION_USAGE_PATH);
  });

  it("is the project-less route when no project is known", () => {
    expect(subscriptionUsagePath("/app/console")).toBe(SUBSCRIPTION_USAGE_PATH);
  });
});

describe("openSubscriptionUsage", () => {
  beforeEach(() => useProjectStore.setState({ selectedTenantGroup: null, selectedProject: null, projects: [] }));
  afterEach(() => setBillingUpgradeNavigator(null));

  it("opens the current project's page", () => {
    const navigate = vi.fn();
    setBillingUpgradeNavigator(navigate);
    useProjectStore.setState({ selectedTenantGroup: "group-3" });
    openSubscriptionUsage();
    expect(navigate).toHaveBeenCalledWith("/app/project/group-3/subscription-usage");
  });

  it("uses the navigator the app set", () => {
    const navigate = vi.fn();
    setBillingUpgradeNavigator(navigate);
    openSubscriptionUsage();
    expect(navigate).toHaveBeenCalledWith(SUBSCRIPTION_USAGE_PATH);
  });

  it("falls back to a page load when none is set", () => {
    const assign = vi.fn();
    const original = window.location;
    Object.defineProperty(window, "location", { configurable: true, value: { ...original, assign } });
    try {
      openSubscriptionUsage();
      expect(assign).toHaveBeenCalledWith(SUBSCRIPTION_USAGE_PATH);
    } finally {
      Object.defineProperty(window, "location", { configurable: true, value: original });
    }
  });
});

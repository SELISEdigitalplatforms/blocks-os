import type { ReactNode } from "react";
import { accessFromGrants, type FeatureAccess } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";

/** A member (not the owner) of the open environment holding exactly `grants`. */
export const memberAccess = (grants: string[]): FeatureAccess => ({
  status: "ready",
  isOwner: false,
  ownerName: "Owner",
  environment: "dev",
  retry: () => undefined,
  ...accessFromGrants(grants, false),
});

/** Wraps `children` in the access of a member holding `grants`. */
export const WithGrants = ({ grants, children }: { grants: string[]; children: ReactNode }) => (
  <FeatureAccessContext.Provider value={memberAccess(grants)}>
    {children}
  </FeatureAccessContext.Provider>
);

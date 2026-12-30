import { createContext, useContext } from "react";
import { OPEN_ACCESS, type FeatureAccess } from "./feature-access";

/**
 * The member's access in the open environment, provided by the environment shell. Outside an
 * environment (project pages, console) nothing provides it and every check answers yes, as before.
 */
export const FeatureAccessContext = createContext<FeatureAccess>(OPEN_ACCESS);

export const useFeatureAccess = () => useContext(FeatureAccessContext);

/** `can(feature, operation)` for rendering a control only when its operation is held (H13). */
export const useCan = () => useFeatureAccess().can;

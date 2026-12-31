import { Navigate } from "react-router";
import { currentProjectId, subscriptionUsagePathOf } from "@/lib/billing-refusal";

/**
 * `/app/project/subscription-usage`: the Subscription & usage page of the current project (selected, or the user's only one).
 * "Upgrade plan" links land here when they do not know the project's id; when OS cannot tell the project either, the console,
 * where the user picks it.
 */
export function CurrentProjectSubscriptionUsage() {
  const projectId = currentProjectId("");
  return <Navigate to={projectId ? subscriptionUsagePathOf(projectId) : "/app/console"} replace />;
}

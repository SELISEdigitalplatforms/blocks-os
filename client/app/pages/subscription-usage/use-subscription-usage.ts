import {
  keepPreviousData,
  useInfiniteQuery,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import {
  IChangePlanPayload,
  subscriptionUsageService,
} from "@/pages/subscription-usage/subscription-usage.service";
import { currentSubscription, planPreviewsByCode, sortPlans } from "@/pages/subscription-usage/subscription-usage.utils";

/**
 * Shares its root with the key other features invalidate when a project's members or
 * environments change (`["subscription-usage"]`), so the usage refreshes after those too.
 */
const SUBSCRIPTION_USAGE_KEY = ["subscription-usage"] as const;
const INVOICE_PAGE_SIZE = 20;

/** The catalog's active plans, in the catalog's order. */
export const useBillingPlans = (enabled = true) =>
  useQuery({
    queryKey: [...SUBSCRIPTION_USAGE_KEY, "plans"],
    queryFn: () => subscriptionUsageService.getPlans(),
    select: (response) => sortPlans(response.data?.items),
    enabled,
    retry: false,
    staleTime: 5 * 60 * 1000,
  });

/** What each plan costs and includes, by plan code, in `currency` (missing: the default plan's). */
export const usePlanPreviews = (currency?: string | null, enabled = true) =>
  useQuery({
    queryKey: [...SUBSCRIPTION_USAGE_KEY, "plan-previews", currency ?? ""],
    queryFn: () => subscriptionUsageService.getPlanPreviews(currency),
    select: (response) => planPreviewsByCode(response.data),
    enabled,
    retry: false,
    staleTime: 5 * 60 * 1000,
  });

const SETUP_POLL_MS = 2000;

/**
 * The project's billing subject and its subscriptions. With `waitForSetup` (a project just created) it asks again
 * until the project has a live subscription: billing is set up in the background.
 */
export const useProjectSubscription = (tenantGroupId?: string, waitForSetup = false) =>
  useQuery({
    queryKey: [...SUBSCRIPTION_USAGE_KEY, "subscription", tenantGroupId],
    queryFn: () => subscriptionUsageService.getProjectSubscription(tenantGroupId as string),
    select: (response) => response.data ?? null,
    enabled: Boolean(tenantGroupId),
    retry: false,
    refetchInterval: (query) =>
      waitForSetup && !currentSubscription(query.state.data?.data?.subscriptions)
        ? SETUP_POLL_MS
        : false,
  });

/** The project's usage per meter and environment over the UTC days [from, to). */
export const useProjectUsage = (tenantGroupId: string | undefined, from: string, to: string) =>
  useQuery({
    queryKey: [...SUBSCRIPTION_USAGE_KEY, "usage", tenantGroupId, from, to],
    queryFn: () =>
      subscriptionUsageService.getProjectUsage({
        tenantGroupId: tenantGroupId as string,
        from,
        to,
        byScope: true,
      }),
    select: (response) => response.data ?? null,
    enabled: Boolean(tenantGroupId),
    retry: false,
    // Keeps the last range on screen while another loads.
    placeholderData: keepPreviousData,
  });

/** The project's invoices, newest first, a page at a time. */
export const useProjectInvoices = (tenantGroupId?: string) =>
  useInfiniteQuery({
    queryKey: [...SUBSCRIPTION_USAGE_KEY, "invoices", tenantGroupId],
    queryFn: ({ pageParam }) =>
      subscriptionUsageService.getProjectInvoices({
        tenantGroupId: tenantGroupId as string,
        after: pageParam,
        limit: INVOICE_PAGE_SIZE,
      }),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.data?.next ?? undefined,
    select: (data) => data.pages.flatMap((page) => page.data?.items ?? []),
    enabled: Boolean(tenantGroupId),
    retry: false,
  });

/** Prices a plan change without making it. */
export const usePreviewPlanChange = () =>
  useMutation({
    mutationFn: (payload: Omit<IChangePlanPayload, "preview">) =>
      subscriptionUsageService.changePlan({ ...payload, preview: true }),
  });

/** Changes the plan, then reloads the project's subscription, usage and invoices. */
export const useChangePlan = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (payload: Omit<IChangePlanPayload, "preview">) =>
      subscriptionUsageService.changePlan({ ...payload, preview: false }),
    onSettled: (_data, _error, payload) =>
      Promise.all(
        ["subscription", "usage", "invoices"].map((part) =>
          queryClient.invalidateQueries({
            queryKey: [...SUBSCRIPTION_USAGE_KEY, part, payload.tenantGroupId],
          }),
        ),
      ),
  });
};

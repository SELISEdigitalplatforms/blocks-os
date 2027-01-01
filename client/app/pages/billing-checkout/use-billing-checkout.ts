import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  billingCheckoutService,
  checkoutStatusOf,
  type ICheckoutView,
} from "./billing-checkout.service";

const CHECKOUT_KEY = ["billing-checkout"] as const;

/** Polls while a payment is being settled (the customer came back before the provider's answer was applied). */
const POLL_MS = 3000;

export const useCheckoutSession = (id: string | undefined, key: string | null) =>
  useQuery({
    queryKey: [...CHECKOUT_KEY, id],
    queryFn: () => billingCheckoutService.getSession(id as string, key as string),
    enabled: Boolean(id && key),
    retry: false,
    refetchOnWindowFocus: false,
    refetchInterval: (query) =>
      checkoutStatusOf(query.state.data as ICheckoutView | undefined) === "AWAITING_PAYMENT"
        ? POLL_MS
        : false,
  });

export const useConfirmCheckout = (id: string | undefined, key: string | null) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ quoteId, idempotencyKey }: { quoteId: string; idempotencyKey: string }) =>
      billingCheckoutService.confirm(id as string, key as string, quoteId, idempotencyKey),
    onSuccess: (view) => queryClient.setQueryData([...CHECKOUT_KEY, id], view),
    // A refusal (the price changed, a payment already in progress) is shown; the session is read again for its new state.
    onError: () => queryClient.invalidateQueries({ queryKey: [...CHECKOUT_KEY, id] }),
  });
};

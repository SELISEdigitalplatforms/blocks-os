import { useCallback, useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useImpersonateStore, tStatic } from "@seliseblocks/genesis-os";
import { projectService as crossProjectService } from "@blocks-identifier/services/project.service";
import { parseSSEBuffer } from "@blocks-ai/shared/utils/parse-sse";
import { isBillingRefusal } from "@/lib/billing-refusal";
import type {
  DomainSetupStepId,
  DomainSetupStepStatus,
  IDomainSetupProgress,
  IDomainSetupResult,
} from "@/models/domain-setup.model";

/** The project the console is showing: the impersonated one while impersonating, else the caller's own. */
export const useProjectTenantId = () => {
  const { isInitialized, isImpersonated, impersonatedTenantId, originalTenantId } =
    useImpersonateStore();
  return { isInitialized, tenantId: isImpersonated ? impersonatedTenantId : originalTenantId };
};

/**
 * DNS records and API base URLs for every domain on the current project. Keyed under
 * ["identifier", "project", tenantId] like the project itself, so every invalidation that
 * refreshes the domain list (add, edit, delete, verify) refreshes this too.
 */
export const useDomainSetupGuide = () => {
  const { isInitialized, tenantId } = useProjectTenantId();

  return useQuery({
    queryKey: ["identifier", "project", tenantId, "domain-setup-guide"],
    queryFn: () => crossProjectService.getDomainSetupGuide(),
    enabled: isInitialized && Boolean(tenantId),
  });
};

export type DomainSetupPhase = "idle" | "running" | "succeeded" | "failed";

export interface IDomainSetupStepState {
  status: "pending" | DomainSetupStepStatus;
  message?: string;
}

export type DomainSetupSteps = Record<DomainSetupStepId, IDomainSetupStepState>;

const initialSteps = (): DomainSetupSteps => ({
  app_dns: { status: "pending" },
  api_dns: { status: "pending" },
  ssl: { status: "pending" },
});

const connectionLostMessage = () => tStatic("os.shared", "USE_DOMAIN_SETUP.CONNECTION_LOST");

/** The `errors` of a request the server answered with a refusal (an `HttpError` with a status), or null. */
const refusalErrors = (thrown: unknown): Record<string, string> | null => {
  if (typeof thrown !== "object" || thrown === null) return null;
  const { status, errors } = thrown as { status?: unknown; errors?: unknown };
  if (typeof status !== "number" || status < 400 || status >= 500) return null;
  return errors && typeof errors === "object" && !Array.isArray(errors)
    ? (errors as Record<string, string>)
    : null;
};

const firstErrorMessage = (errors?: Record<string, string> | null) =>
  (errors && Object.values(errors)[0]) || tStatic("os.shared", "USE_DOMAIN_SETUP.SETUP_FAILED");

/**
 * Runs `Domain/ConfigureStream` and follows its progress. The run itself belongs to the
 * server: leaving the page only stops listening, so the project is refetched at the end
 * whatever happened to the connection.
 */
export const useDomainSetupStream = () => {
  const queryClient = useQueryClient();
  const [phase, setPhase] = useState<DomainSetupPhase>("idle");
  const [steps, setSteps] = useState<DomainSetupSteps>(initialSteps);
  const [error, setError] = useState<string | null>(null);
  // True when billing refused the setup (the project's plan does not include it): the dialog then
  // offers the plan upgrade instead of another try.
  const [billingRefused, setBillingRefused] = useState(false);
  const abortRef = useRef<AbortController | null>(null);

  useEffect(() => () => abortRef.current?.abort(), []);

  const start = useCallback(
    async (domain: string) => {
      abortRef.current?.abort();
      const controller = new AbortController();
      abortRef.current = controller;

      setPhase("running");
      setSteps(initialSteps());
      setError(null);
      setBillingRefused(false);

      let result: IDomainSetupResult | null = null;
      // The server's refusal before the stream started (HTTP 4xx, e.g. billing's 403): genesis's
      // HttpClient throws it with the body's `errors`.
      let refusal: Record<string, string> | null = null;

      try {
        const stream = await crossProjectService.configureDomainStream(
          { cookieDomain: domain },
          controller.signal,
        );
        const reader = stream.getReader();
        const decoder = new TextDecoder();
        let buffer = "";

        for (;;) {
          const { done, value } = await reader.read();
          if (done) break;
          buffer += decoder.decode(value, { stream: true });
          const { events, remaining } = parseSSEBuffer(buffer);
          buffer = remaining;

          for (const { eventType, eventData } of events) {
            if (eventType === "step") {
              const progress = eventData as unknown as IDomainSetupProgress;
              setSteps((current) => ({
                ...current,
                [progress.step]: {
                  status: progress.status,
                  message: progress.message ?? undefined,
                },
              }));
            } else if (eventType === "result") {
              result = eventData as unknown as IDomainSetupResult;
            }
          }
        }
      } catch (thrown) {
        // Handled below: no result and no refusal means the outcome is unknown to us
        refusal = refusalErrors(thrown);
      }

      if (controller.signal.aborted) return;

      await queryClient.invalidateQueries({ queryKey: ["identifier", "project"] });

      if (result?.isSuccess) {
        setPhase("succeeded");
        return;
      }

      if (result) setError(firstErrorMessage(result.errors));
      else if (refusal) {
        setError(firstErrorMessage(refusal));
        setBillingRefused(isBillingRefusal(refusal));
      } else setError(connectionLostMessage());
      setPhase("failed");
    },
    [queryClient],
  );

  const reset = useCallback(() => {
    abortRef.current?.abort();
    abortRef.current = null;
    setPhase("idle");
    setSteps(initialSteps());
    setError(null);
    setBillingRefused(false);
  }, []);

  return { phase, steps, error, billingRefused, start, reset };
};

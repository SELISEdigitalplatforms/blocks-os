"use client";

import { AlertTriangle, CheckCircle2, HelpCircle, Loader2, type LucideIcon } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import type { AtomicBatchAvailabilityState } from "@/cross-modules/data-gateway/hooks/use-data-gateway-configuration";

const I18N_MODULE = "os.data-gateway";

const LOOK: Record<AtomicBatchAvailabilityState, { icon: LucideIcon; iconClass?: string; text: string; tone: string }> = {
  checking: {
    icon: Loader2,
    iconClass: "animate-spin",
    text: "DATA_GATEWAY_CONTENTS.ATOMIC_BATCH_CHECKING",
    tone: "text-muted-foreground",
  },
  available: {
    icon: CheckCircle2,
    text: "DATA_GATEWAY_CONTENTS.ATOMIC_BATCH_AVAILABLE",
    tone: "text-success",
  },
  not_available: {
    icon: AlertTriangle,
    text: "DATA_GATEWAY_CONTENTS.ATOMIC_BATCH_NOT_AVAILABLE",
    tone: "text-warning-800",
  },
  unknown: {
    icon: HelpCircle,
    text: "DATA_GATEWAY_CONTENTS.ATOMIC_BATCH_UNKNOWN",
    tone: "text-muted-foreground",
  },
};

/** One line under the custom data-source fields: whether all-or-nothing batches work on the saved source. */
export function AtomicBatchAvailabilityLine({ state }: Readonly<{ state: AtomicBatchAvailabilityState }>) {
  const { t } = useT(I18N_MODULE);
  const { icon: Icon, iconClass, text, tone } = LOOK[state];
  return (
    <p
      role="status"
      aria-live="polite"
      data-state={state}
      className={cn("flex items-start gap-2 text-xs", tone)}
    >
      <Icon className={cn("mt-px h-3.5 w-3.5 shrink-0", iconClass)} aria-hidden="true" />
      <span>{t(text)}</span>
    </p>
  );
}

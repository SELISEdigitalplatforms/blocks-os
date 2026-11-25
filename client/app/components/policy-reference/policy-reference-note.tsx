"use client";

import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Info } from "lucide-react";

import {
  DEFAULT_POLICY_REFERENCE_I18N,
  type PolicyReference,
  type PolicyReferenceI18nModule,
} from "@/components/policy-reference/policy-reference.model";
import { indexFields } from "@/components/policy-reference/policy-reference-summary";

/**
 * The always-visible note on a rule set that uses "exists in another schema" (PD4): one lookup per request, the
 * target's own access rules aren't applied, no access past 5,000 values or when the target changes, and the index
 * that keeps it fast (WHERE fields, then the field collected).
 */
export function PolicyReferenceNote({
  reference,
  i18nModule = DEFAULT_POLICY_REFERENCE_I18N,
  className,
}: Readonly<{ reference: PolicyReference; i18nModule?: PolicyReferenceI18nModule; className?: string }>) {
  const { t } = useT(i18nModule);
  return (
    <div
      role="note"
      className={cn(
        "flex items-start gap-2.5 rounded-md border border-access-inherited-border bg-access-inherited-bg px-3 py-2.5 text-access-inherited-fg",
        className,
      )}
    >
      <Info className="mt-px h-4 w-4 shrink-0" aria-hidden />
      <p className="min-w-0 text-xs leading-relaxed">
        {t("POLICY_REFERENCE.NOTE", { target: reference.schemaName, fields: indexFields(reference).join(", ") })}
      </p>
    </div>
  );
}

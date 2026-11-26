"use client";

import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Info } from "lucide-react";
import { useId, useState } from "react";

import {
  DEFAULT_POLICY_REFERENCE_I18N,
  type PolicyReference,
  type PolicyReferenceI18nModule,
} from "@/components/policy-reference/policy-reference.model";
import { indexFields } from "@/components/policy-reference/policy-reference-summary";

/**
 * The limits line under a lookup rule (PD4): one lookup per request, at most 5,000 values, and the index that keeps
 * it fast (WHERE fields, then the field collected). "How it works" opens the full note in place: the target's own
 * access rules aren't applied, and no access past 5,000 values or when the target changes.
 */
export function PolicyReferenceNote({
  reference,
  i18nModule = DEFAULT_POLICY_REFERENCE_I18N,
  className,
}: Readonly<{ reference: PolicyReference; i18nModule?: PolicyReferenceI18nModule; className?: string }>) {
  const { t } = useT(i18nModule);
  const [open, setOpen] = useState(false);
  const noteId = useId();
  const values = { target: reference.schemaName, fields: indexFields(reference).join(", ") };
  return (
    <div className={cn("flex flex-col gap-1.5", className)}>
      <div className="flex items-start gap-1.5 text-[11.5px] leading-relaxed text-muted-foreground">
        <Info className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden />
        <span className="min-w-0 flex-1">{t("POLICY_REFERENCE.LIMITS", values)}</span>
        <button
          type="button"
          aria-expanded={open}
          aria-controls={noteId}
          onClick={() => setOpen(!open)}
          className="shrink-0 font-medium text-primary hover:underline focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40"
        >
          {t("POLICY_REFERENCE.HOW_IT_WORKS")}
        </button>
      </div>
      {open && (
        <p id={noteId} role="note" className="rounded-md bg-muted/50 px-3 py-2 text-xs leading-relaxed text-foreground/80">
          {t("POLICY_REFERENCE.NOTE", values)}
        </p>
      )}
    </div>
  );
}

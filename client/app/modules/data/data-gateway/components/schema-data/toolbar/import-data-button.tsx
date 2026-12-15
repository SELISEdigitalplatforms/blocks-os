"use client";

import { useId, type RefObject } from "react";
import { Upload } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";

interface ImportDataButtonProps {
  /** Why the button can't be used (schema not live, import running); undefined when it can. */
  disabledReason?: string;
  onClick: () => void;
  buttonRef?: RefObject<HTMLButtonElement | null>;
}

/**
 * Opens the Data tab's import modal (#386), next to Export data and in its style. Unlike Export data it does not depend
 * on the tab having records: importing into an empty schema is a main use (H1).
 */
export function ImportDataButton({
  disabledReason,
  onClick,
  buttonRef,
}: Readonly<ImportDataButtonProps>) {
  const { t } = useT("data.gateway.schema");
  const reasonId = useId();
  const label = t("DATA_IMPORT.IMPORT_DATA");
  const disabled = disabledReason !== undefined;
  // `aria-disabled` rather than `disabled`: the button stays one focusable node, so the tooltip can show its reason
  // and focus can return to it when the modal closes while an import runs (C1, C16).
  return (
    <span className="inline-flex">
      <Tooltip>
        <TooltipTrigger asChild>
          <Button
            ref={buttonRef}
            // The Data tab renders inside the schema structure <form>; a default (submit) button would submit it (C18).
            type="button"
            size="icon"
            variant="ghost"
            className="h-8 w-8 aria-disabled:cursor-not-allowed aria-disabled:opacity-50"
            onClick={disabled ? undefined : onClick}
            aria-disabled={disabled || undefined}
            title={label}
            aria-label={label}
            aria-describedby={disabled ? reasonId : undefined}
            data-testid="import-data-button"
          >
            <Upload className="h-4 w-4" aria-hidden="true" />
          </Button>
        </TooltipTrigger>
        {disabled && <TooltipContent className="max-w-xs text-xs">{disabledReason}</TooltipContent>}
      </Tooltip>
      {disabled && (
        <span id={reasonId} className="sr-only">
          {disabledReason}
        </span>
      )}
    </span>
  );
}

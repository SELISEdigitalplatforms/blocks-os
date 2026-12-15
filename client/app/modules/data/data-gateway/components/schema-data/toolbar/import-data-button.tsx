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
  const button = (
    <Button
      ref={buttonRef}
      // The Data tab renders inside the schema structure <form>; a default (submit) button would submit it (C18).
      type="button"
      size="icon"
      variant="ghost"
      className="h-8 w-8"
      onClick={onClick}
      disabled={disabledReason !== undefined}
      title={label}
      aria-label={label}
      aria-describedby={disabledReason === undefined ? undefined : reasonId}
      data-testid="import-data-button"
    >
      <Upload className="h-4 w-4" aria-hidden="true" />
    </Button>
  );
  if (disabledReason === undefined) return button;

  // A disabled button fires no pointer events, so the tooltip hangs off a wrapper (C1).
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <span tabIndex={0} className="inline-flex">
          {button}
          <span id={reasonId} className="sr-only">
            {disabledReason}
          </span>
        </span>
      </TooltipTrigger>
      <TooltipContent className="max-w-xs text-xs">{disabledReason}</TooltipContent>
    </Tooltip>
  );
}

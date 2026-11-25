"use client";

import { useMemo, useRef, useState } from "react";
import { KeyRound } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { useSecrets } from "@/modules/logic/hooks/use-secrets";
import { buildVarToken } from "@/modules/logic/lib/var-token";
import { duplicateNameIds, shortId } from "@/modules/logic/lib/secret-names";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";

export type SecretPickerProps = {
  /** Receives the `{{$VAR.name}}` token; the caller inserts it into the value. */
  onPick: (token: string) => void;
  /** What the picker fills, for its accessible name, e.g. "Body" or "Headers row 2 value". */
  target: string;
  /** Keeps the button visible while the popover is open, since focus leaves the input. */
  onOpenChange?: (open: boolean) => void;
  className?: string;
};

/**
 * Key button that sits inside an input's right edge and lists the tenant's secrets in a popover.
 * Each picker calls `useSecrets()` itself; react-query shares the one fetch between them.
 */
export const SecretPicker = ({ onPick, target, onOpenChange, className }: SecretPickerProps) => {
  const { t } = useT("logic.workflow.nodes.inspector");
  const [open, setOpen] = useState(false);
  // After a pick the caller focuses its own control; the popover must not pull focus back to this button.
  const pickedRef = useRef(false);
  const { data, isLoading, isError } = useSecrets();
  const secrets = useMemo(() => data ?? [], [data]);
  // Same-named variables carry their id so they can be told apart; unique names stay plain.
  const duplicates = useMemo(() => duplicateNameIds(secrets), [secrets]);

  const changeOpen = (next: boolean) => {
    setOpen(next);
    onOpenChange?.(next);
  };

  let status = t("SECRET_PICKER.NO_SECRET_KEYS_ADD");
  if (isError) status = t("SECRET_PICKER.UNABLE_TO_LOAD_SECRET");
  else if (isLoading) status = t("SECRET_PICKER.LOADING_SECRET_KEYS");

  return (
    <Popover open={open} onOpenChange={changeOpen}>
      <PopoverTrigger asChild>
        <Button
          type="button"
          variant="ghost"
          size="icon"
          aria-label={t("SECRET_PICKER.INSERT_A_CONFIGURATION_VARIABLE", { target })}
          title={t("SECRET_PICKER.INSERT_A_CONFIGURATION_VARIABLE_2")}
          // Keep the caret where it is: the pick is inserted there.
          onMouseDown={(event) => event.preventDefault()}
          className={cn(
            "h-7 w-7 rounded-sm text-muted-foreground hover:bg-muted hover:text-primary",
            open && "bg-muted text-primary",
            className,
          )}
        >
          <KeyRound className="h-3.5 w-3.5" />
        </Button>
      </PopoverTrigger>
      <PopoverContent
        align="end"
        className="w-60 p-0"
        onCloseAutoFocus={(event) => {
          if (!pickedRef.current) return;
          pickedRef.current = false;
          event.preventDefault();
        }}
      >
        <Command>
          {secrets.length > 5 ? (
            <CommandInput placeholder={t("SECRET_PICKER.SEARCH_VARIABLES")} />
          ) : null}
          <CommandList className="max-h-60">
            <CommandEmpty>{secrets.length ? t("SECRET_PICKER.NO_MATCH") : status}</CommandEmpty>
            {secrets.length ? (
              <CommandGroup heading={t("SECRET_PICKER.CONFIGURATION_VARIABLES")}>
                {secrets.map((secret) => (
                  <CommandItem
                    key={secret.id}
                    // cmdk keys items by `value`, so same-named secrets need the id to stay distinct.
                    value={duplicates.has(secret.id) ? `${secret.name} ${secret.id}` : secret.name}
                    onSelect={() => {
                      pickedRef.current = true;
                      changeOpen(false);
                      onPick(buildVarToken(secret.name));
                    }}
                    className="font-mono text-xs"
                  >
                    <span className="min-w-0 truncate">{secret.name}</span>
                    {duplicates.has(secret.id) ? (
                      <span className="ml-auto shrink-0 text-muted-foreground" title={secret.id}>
                        ({shortId(secret.id)})
                      </span>
                    ) : null}
                  </CommandItem>
                ))}
              </CommandGroup>
            ) : null}
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  );
};

"use client";

import { CommandGroup, CommandItem, CommandSeparator } from "@/components/ui-kits/command/command";

/** One operator of the "Another schema" group: its one-line explanation and, when it can't be picked, why. */
export interface PolicyReferenceOperatorOption {
  value: string;
  label: string;
  hint: string;
  reason?: string;
}

/**
 * The lookup operators at the end of an access rule's operator menu, below a divider (PD1), used by both policy
 * editors inside their operator popover's `CommandList`. An option with a `reason` is shown disabled, saying why.
 */
export function PolicyReferenceOperatorGroup({
  options,
  onPick,
}: Readonly<{ options: readonly PolicyReferenceOperatorOption[]; onPick: (value: string) => void }>) {
  return (
    <>
      <CommandSeparator />
      <CommandGroup>
        {options.map((option) => (
          <CommandItem
            key={option.value}
            disabled={Boolean(option.reason)}
            onSelect={() => onPick(option.value)}
            className="flex-col items-start gap-0.5"
          >
            <span>{option.label}</span>
            <span className="text-[11px] leading-snug text-muted-foreground">{option.hint}</span>
            {option.reason && (
              <span className="text-[11px] font-medium leading-snug text-warning-800 dark:text-warning-500">{option.reason}</span>
            )}
          </CommandItem>
        ))}
      </CommandGroup>
    </>
  );
}

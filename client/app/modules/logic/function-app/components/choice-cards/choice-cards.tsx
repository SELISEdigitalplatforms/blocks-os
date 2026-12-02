import type { ReactNode } from "react";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { cn } from "@/lib/utils";

export interface IChoice<T extends string> {
  value: T;
  title: ReactNode;
  description?: ReactNode;
  disabled?: boolean;
}

interface IChoiceCardsProps<T extends string> {
  name: string;
  label: string;
  value: T;
  choices: IChoice<T>[];
  onChange: (value: T) => void;
  className?: string;
}

/** One-of-many as bordered cards (title + hint), on the kit's radio group so keyboard and screen readers work. */
export const ChoiceCards = <T extends string>({ name, label, value, choices, onChange, className }: IChoiceCardsProps<T>) => (
  <RadioGroup aria-label={label} value={value} onValueChange={(next) => onChange(next as T)} className={cn("flex flex-col gap-2", className)}>
    {choices.map((choice) => {
      const id = `${name}-${choice.value}`;
      return (
        <label
          key={choice.value}
          htmlFor={id}
          className={cn(
            "flex cursor-pointer items-start gap-2.5 rounded-lg border p-3 text-left transition-colors",
            value === choice.value ? "border-primary bg-blocks-primary-25" : "border-border hover:bg-surface-app",
            choice.disabled && "cursor-not-allowed opacity-50",
          )}
        >
          <RadioGroupItem id={id} value={choice.value} disabled={choice.disabled} className="mt-0.5" />
          <span className="flex min-w-0 flex-col gap-0.5">
            <span className="text-xs font-semibold">{choice.title}</span>
            {choice.description && <span className="text-xs leading-relaxed text-medium-emphasis">{choice.description}</span>}
          </span>
        </label>
      );
    })}
  </RadioGroup>
);

import { forwardRef, type HTMLAttributes } from "react";
import { cn } from "@/lib/utils";

export const Card = forwardRef<HTMLDivElement, HTMLAttributes<HTMLDivElement>>(
  ({ className, ...props }, ref) => (
    <div
      ref={ref}
      className={cn("rounded-sm bg-card text-card-foreground shadow-surface-ring", className)}
      {...props}
    />
  ),
);
Card.displayName = "ConsoleCard";

export const CardTitle = forwardRef<HTMLDivElement, HTMLAttributes<HTMLDivElement>>(
  ({ className, ...props }, ref) => (
    <div ref={ref} className={cn("font-semibold tracking-tight", className)} {...props} />
  ),
);
CardTitle.displayName = "ConsoleCardTitle";

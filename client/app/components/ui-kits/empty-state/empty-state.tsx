import { Card, CardContent } from "@/components/ui-kits/card/card";
import { cn } from "@/lib/utils";
import type { LucideIcon } from "lucide-react";
import type { AriaRole, ReactNode } from "react";

interface EmptyStateProps {
  icon: LucideIcon;
  title: string;
  description: string;
  className?: string;
  /** Call to action rendered under the description, e.g. the button that creates the first item. */
  action?: ReactNode;
  /** ARIA role for the description, e.g. "alert" so screen readers announce it on its own. */
  descriptionRole?: AriaRole;
}

export function EmptyState({
  icon: Icon,
  title,
  description,
  className,
  action,
  descriptionRole,
}: Readonly<EmptyStateProps>) {
  return (
    <Card data-empty-state="" className={className}>
      <CardContent className="flex flex-col items-center justify-center py-16">
        <div
          data-empty-state-icon=""
          className="mb-4 flex h-14 w-14 items-center justify-center rounded-full bg-muted"
        >
          <Icon className="h-7 w-7 text-muted-foreground" />
        </div>
        <p className="text-base font-medium text-high-emphasis">{title}</p>
        <p role={descriptionRole} className="mt-1 text-sm text-muted-foreground">
          {description}
        </p>
        {action && <div className="mt-6">{action}</div>}
      </CardContent>
    </Card>
  );
}

export { cn };

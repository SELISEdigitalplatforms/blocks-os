import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { cn } from "@/lib/utils";

type ConfigsTableShellProps = {
  title?: React.ReactNode;
  toolbar?: React.ReactNode;
  /** Omitted, or null, when there is nothing to page through. */
  footer?: React.ReactNode;
  bodyMinHeightClass?: string;
  children: React.ReactNode;
};

export const ConfigsTableShell = ({
  title,
  toolbar,
  footer,
  bodyMinHeightClass = "min-h-[280px]",
  children,
}: ConfigsTableShellProps) => {
  const hasHeader = !!title || !!toolbar;
  return (
    <Card>
      {hasHeader ? (
        <CardHeader className={cn(title ? "flex flex-col gap-4" : undefined)}>
          {title ? <CardTitle>{title}</CardTitle> : null}
          {toolbar}
        </CardHeader>
      ) : null}
      <CardContent className="flex flex-col p-0">
        {/* No extra side padding: the card's own padding already lines the table up with the
            toolbar above it, and the first and last cells drop theirs so their text does too. */}
        <div
          className={cn(
            "flex flex-1 flex-col [&_tr>:first-child]:pl-0 [&_tr>:last-child]:pr-0",
            bodyMinHeightClass,
          )}
        >
          {children}
        </div>
        {footer ? (
          <div className="mt-auto flex items-center justify-end border-t py-4">{footer}</div>
        ) : null}
      </CardContent>
    </Card>
  );
};

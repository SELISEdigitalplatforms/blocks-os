import { Link, useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { EllipsisVertical } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import { FunctionStatusChip } from "@/modules/logic/functions/components/function-status-chip";
import { formatRelativeTime, formatRunCount } from "@/modules/logic/functions/utils/format";
import { ProxyMethodBadge } from "@/modules/logic/proxy/components/proxy-method-badge";
import type { ProxyMethod } from "@/modules/logic/proxy/types";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { useHistory } from "@/modules/logic/function-app/hooks/use-workspace";
import { useFunctionRunSummary } from "@/modules/logic/function-app/hooks/use-monitor";
import { invokedBy, primaryRoute, type IFunctionRow } from "@/modules/logic/function-app/utils/function-list";
import { functionFile } from "@/modules/logic/function-app/utils/workspace";

const HEAD_CLASS = "px-6 pb-0 pt-2 text-base";
const CELL_CLASS =
  "border-y border-border bg-background px-6 py-5 text-base transition-colors group-hover:bg-muted/50";

const SKELETON_KEYS = ["s1", "s2", "s3", "s4", "s5", "s6", "s7", "s8", "s9", "s10"];

const HeadCell = ({ label, className }: { label: string; className?: string }) => (
  <TableHead className={cn(HEAD_CLASS, className)}>
    <div className="font-bold text-medium-emphasis">{label}</div>
  </TableHead>
);

/** The file's newest commit (uncommitted changes show as "not committed"). */
const LastCommitCell = ({ row }: { row: IFunctionRow }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data } = useHistory(0, 1, functionFile(row.id), { enabled: row.mark !== "A" });
  if (row.mark === "A") return <span className="text-sm text-muted-foreground">{t("TABLE.NOT_COMMITTED")}</span>;
  const commit = data?.items[0];
  return commit ? (
    <code className="font-mono text-sm font-semibold text-primary" title={commit.message}>
      {shortId(commit.id)}
    </code>
  ) : (
    <span className="text-sm text-muted-foreground">—</span>
  );
};

const RunCells = ({ functionId }: { functionId: string }) => {
  const summary = useFunctionRunSummary(functionId);
  return (
    <>
      <TableCell className={CELL_CLASS}>
        <span className="whitespace-nowrap text-sm">{summary.runs24h === null ? "—" : formatRunCount(summary.runs24h)}</span>
      </TableCell>
      <TableCell className={CELL_CLASS}>
        <span className="whitespace-nowrap text-sm text-muted-foreground">
          {summary.lastRunAt ? formatRelativeTime(summary.lastRunAt) : "—"}
        </span>
      </TableCell>
    </>
  );
};

const NameCell = ({ row }: { row: IFunctionRow }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Link
        to={scoped(FUNCTION_APP_ROUTES.DETAIL(row.id))}
        className="truncate font-semibold hover:text-primary hover:underline"
        onClick={(event) => event.stopPropagation()}
      >
        {row.entry.name}
      </Link>
      <FunctionStatusChip status={row.status} />
      {row.mark && <ChangeMark mark={row.mark} />}
      {row.hasUndeployedChanges && (
        <span className="whitespace-nowrap text-xs text-muted-foreground">{t("TABLE.UNPUBLISHED_CHANGES")}</span>
      )}
      {row.missingSecrets.length > 0 && (
        <Tooltip>
          <TooltipTrigger asChild>
            <span className="whitespace-nowrap rounded-full bg-warning-50 px-2 py-0.5 text-xs font-medium text-warning-800">
              {t("TABLE.NEEDS_SECRET")}
            </span>
          </TooltipTrigger>
          <TooltipContent>{t("TABLE.NEEDS_SECRET_HINT", { names: row.missingSecrets.join(", ") })}</TooltipContent>
        </Tooltip>
      )}
    </div>
  );
};

const RouteCell = ({ row }: { row: IFunctionRow }) => {
  const route = primaryRoute(row.entry);
  if (!route) return <span className="text-sm text-muted-foreground">—</span>;
  return (
    <div className="flex items-center gap-2">
      {route.method && <ProxyMethodBadge method={route.method as ProxyMethod} />}
      <code className="truncate font-mono text-sm text-muted-foreground">{route.path}</code>
    </div>
  );
};

interface IAppFunctionsTableProps {
  rows: IFunctionRow[];
  isLoading: boolean;
  onDelete: (row: IFunctionRow) => void;
  skeletonRows?: number;
}

/** The Functions tab: the same detached-row table as the old list, fed from the workspace. */
export const AppFunctionsTable = ({ rows, isLoading, onDelete, skeletonRows = 6 }: IAppFunctionsTableProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();

  if (isLoading) {
    return (
      <Table className="border-separate border-spacing-y-4" aria-busy="true">
        <TableBody>
          {SKELETON_KEYS.slice(0, skeletonRows).map((key) => (
            <TableRow key={key} className="border-0">
              <TableCell colSpan={7} className="rounded-lg border border-border bg-background p-4">
                <Skeleton className="h-12 w-full" />
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    );
  }

  return (
    <Table className="min-w-[920px] border-separate border-spacing-y-4">
      <TableHeader className="[&_tr]:border-0">
        <TableRow className="border-0">
          <HeadCell label={t("TABLE.FUNCTION")} />
          <HeadCell label={t("TABLE.ROUTE")} />
          <HeadCell label={t("TABLE.INVOKED_BY")} />
          <HeadCell label={t("TABLE.LAST_COMMIT")} className="w-[130px]" />
          <HeadCell label={t("TABLE.RUNS_24H")} className="w-[120px]" />
          <HeadCell label={t("TABLE.LAST_RUN")} className="w-[140px]" />
          <TableHead className={cn("w-[64px]", HEAD_CLASS)}>
            <span className="sr-only">{t("TABLE.ROW_ACTIONS")}</span>
          </TableHead>
        </TableRow>
      </TableHeader>
      <TableBody className="[&_tr:last-child]:border-0">
        {rows.map((row) => (
          <TableRow
            key={row.id}
            className="group cursor-pointer border-0"
            onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.DETAIL(row.id)))}
          >
            <TableCell className={cn("min-w-[300px] rounded-l-lg border-l", CELL_CLASS)}>
              <NameCell row={row} />
            </TableCell>
            <TableCell className={CELL_CLASS}>
              <RouteCell row={row} />
            </TableCell>
            <TableCell className={CELL_CLASS}>
              <span className="text-sm text-muted-foreground">{invokedBy(row.entry, row.actions)}</span>
            </TableCell>
            <TableCell className={CELL_CLASS}>
              <LastCommitCell row={row} />
            </TableCell>
            <RunCells functionId={row.id} />
            <TableCell className={cn("rounded-r-lg border-r", CELL_CLASS)} onClick={(event) => event.stopPropagation()}>
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button variant="ghost" size="icon" aria-label={t("TABLE.ROW_ACTIONS")}>
                    <EllipsisVertical className="h-4 w-4" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end">
                  <DropdownMenuItem onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.DETAIL(row.id)))}>
                    {t("TABLE.OPEN")}
                  </DropdownMenuItem>
                  <DropdownMenuItem className="text-error" onClick={() => onDelete(row)}>
                    {t("TABLE.DELETE")}
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};

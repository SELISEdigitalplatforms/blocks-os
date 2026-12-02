import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import type { IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";
import type { ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/functions/utils/format";

interface IHistoryTableProps {
  commits: IWorkspaceCommit[];
  isLoading: boolean;
  deployedCommitId: string | null;
  /** The commit that was live before (what a rollback returns to). */
  previousCommitId?: string | null;
  /** An uncommitted change shown as the first row ("Not committed"). */
  pending?: Mark | null;
  showFiles?: boolean;
}

/** Commits, newest first; a row opens what the commit changed. The live commit carries "Live". */
export const HistoryTable = ({ commits, isLoading, deployedCommitId, previousCommitId, pending, showFiles = false }: IHistoryTableProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  if (isLoading) return <Skeleton className="h-40 w-full" />;
  if (commits.length === 0 && !pending) return <p className="py-10 text-center text-sm text-medium-emphasis">{t("HISTORY.EMPTY")}</p>;
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{t("HISTORY.COMMIT")}</TableHead>
          <TableHead>{t("HISTORY.MESSAGE")}</TableHead>
          <TableHead>{t("HISTORY.BY")}</TableHead>
          <TableHead>{t("HISTORY.WHEN")}</TableHead>
          {showFiles && <TableHead>{t("HISTORY.FILES")}</TableHead>}
          <TableHead>{t("HISTORY.DEPLOYED")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {pending && (
          <TableRow>
            <TableCell>
              <ChangeMark mark={pending} />
            </TableCell>
            <TableCell className="text-sm text-medium-emphasis" colSpan={showFiles ? 5 : 4}>
              {t("HISTORY.NOT_COMMITTED")}
            </TableCell>
          </TableRow>
        )}
        {commits.map((commit) => (
          <TableRow key={commit.id} className="cursor-pointer" onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.COMMIT(commit.id)))}>
            <TableCell>
              <code className="font-mono text-xs font-semibold text-primary">{shortId(commit.id)}</code>
            </TableCell>
            <TableCell className="max-w-[420px] truncate text-sm">{commit.message}</TableCell>
            <TableCell className="text-sm text-medium-emphasis">{commit.authorEmail ?? commit.authorId}</TableCell>
            <TableCell className="text-sm text-medium-emphasis" title={formatAbsoluteTime(commit.createdAt)}>
              {formatRelativeTime(commit.createdAt)}
            </TableCell>
            {showFiles && <TableCell className="text-sm">{commit.fileCount}</TableCell>}
            <TableCell>
              {commit.id === deployedCommitId && (
                <Badge variant="success" className="w-fit rounded-md">
                  {t("HISTORY.LIVE")}
                </Badge>
              )}
              {commit.id === previousCommitId && <span className="text-xs text-medium-emphasis">{t("HISTORY.WAS_LIVE")}</span>}
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};

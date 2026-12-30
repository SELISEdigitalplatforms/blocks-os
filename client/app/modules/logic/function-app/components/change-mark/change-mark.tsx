import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";

const STYLE: Record<Mark, string> = {
  A: "bg-green-50 text-green-700",
  M: "bg-warning-50 text-warning-800",
  D: "bg-red-50 text-red-700",
  R: "bg-green-50 text-green-700",
  C: "bg-red-100 text-red-800",
};

const TITLE_KEY: Record<Mark, string> = {
  A: "CHANGE_MARK.ADDED",
  M: "CHANGE_MARK.MODIFIED",
  D: "CHANGE_MARK.DELETED",
  R: "CHANGE_MARK.RENAMED",
  C: "CHANGE_MARK.CONFLICT",
};

/** The one-letter mark of an uncommitted change (A added, M changed, D deleted, R renamed, C conflict). */
export const ChangeMark = ({ mark, className }: { mark: Mark; className?: string }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span
      title={t(TITLE_KEY[mark])}
      aria-label={t(TITLE_KEY[mark])}
      className={cn(
        "inline-grid h-[18px] w-[18px] shrink-0 place-items-center rounded-sm font-mono text-[11px] font-bold leading-none",
        STYLE[mark],
        className,
      )}
    >
      {mark}
    </span>
  );
};

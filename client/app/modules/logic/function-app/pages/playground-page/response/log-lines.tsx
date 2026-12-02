import { cn } from "@/lib/utils";
import type { IRunLogLine } from "@/modules/logic/function-app/types/function-app.types";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";

const LEVEL_CLASS: Record<string, string> = {
  info: "text-blue-700 dark:text-blue-300",
  warn: "text-warning-800",
  error: "text-error",
};

/** The log lines of one run (`ctx.log`), oldest first. */
export const LogLines = ({ lines, emptyText }: Readonly<{ lines: IRunLogLine[]; emptyText: string }>) => {
  if (lines.length === 0) return <p className="px-3 py-2 text-xs text-medium-emphasis">{emptyText}</p>;
  return (
    <ol className="flex flex-col py-1 font-mono text-xs">
      {lines.map((line) => (
        <li key={`${line.podName}-${line.seq}-${line.at}`} className="flex gap-3 px-3 py-1">
          <span className="shrink-0 text-low-emphasis">{formatTimeOfDay(line.at)}</span>
          <span className={cn("w-10 shrink-0", LEVEL_CLASS[line.level] ?? "text-medium-emphasis")}>{line.level}</span>
          <span className="min-w-0 whitespace-pre-wrap break-words">{line.message}</span>
        </li>
      ))}
    </ol>
  );
};

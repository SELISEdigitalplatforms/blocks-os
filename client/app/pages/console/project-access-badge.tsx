import { consoleText } from "@/pages/console/console-text";
import { Badge } from "@/components/ui-kits/badge/badge";
import { LockKeyhole, UsersRound } from "lucide-react";

export const ProjectAccessBadge = ({ isShared }: { isShared: boolean }) => (
  <Badge
    variant="outline"
    className={
      isShared
        ? "inline-flex w-fit items-center gap-1 rounded-full border-primary/20 bg-primary/[0.06] px-2 py-0.5 text-[11px] font-medium text-primary"
        : "inline-flex w-fit items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-medium text-muted-foreground"
    }
  >
    {isShared ? (
      <UsersRound className="h-3 w-3" aria-hidden="true" />
    ) : (
      <LockKeyhole className="h-3 w-3" aria-hidden="true" />
    )}
    {isShared ? consoleText("SHARED") : consoleText("PRIVATE")}
  </Badge>
);

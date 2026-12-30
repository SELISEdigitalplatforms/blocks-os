import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ChevronDown, FileDown, FileUp, History, Send } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_APP_ROUTES,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { SCM_IDS } from "@/modules/logic/function-app/components/scm/scm-open";
import {
  runCommand,
  useHasCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import type { ReactNode } from "react";
import { useCan } from "@/lib/feature-access/feature-access-context";

const MenuText = ({
  icon,
  title,
  hint,
}: Readonly<{ icon: ReactNode; title: string; hint: string }>) => (
  <>
    <span aria-hidden="true" className="mt-0.5 text-muted-foreground">
      {icon}
    </span>
    <span className="flex flex-col">
      <span className="text-sm font-medium">{title}</span>
      <span className="text-xs text-muted-foreground">{hint}</span>
    </span>
  </>
);

const ITEM = "cursor-pointer items-start gap-2.5 py-2";

/**
 * The header's "More" menu: Playground and History ("Test and versions"), and Import / Export ("Move code") when a
 * feature offers them. Arrow keys and Enter pick, Escape closes and returns focus to the button, a click outside closes.
 */
export const MoreMenu = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  // Import and export need `functions::manage` (SPEC37 H13).
  const canManage = useCan()("functions", "manage");
  const canImport = useHasCommand(WORKBENCH_COMMANDS.IMPORT) && canManage;
  const canExport = useHasCommand(WORKBENCH_COMMANDS.EXPORT) && canManage;

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="outline" className="gap-1.5">
          <span>{t("HEADER.MORE")}</span>
          <ChevronDown className="h-4 w-4" aria-hidden="true" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-72">
        <DropdownMenuGroup>
          <DropdownMenuLabel className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">
            {t("HEADER.GROUP_TEST")}
          </DropdownMenuLabel>
          <DropdownMenuItem asChild className={ITEM}>
            <Link to={scoped(FUNCTION_APP_ROUTES.PLAYGROUND)}>
              <MenuText
                icon={<Send className="h-4 w-4" />}
                title={t("WORKBENCH.PLAYGROUND")}
                hint={t("HEADER.PLAYGROUND_HINT")}
              />
            </Link>
          </DropdownMenuItem>
          <DropdownMenuItem
            className={ITEM}
            onSelect={() => runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, SCM_IDS.VIEW)}
          >
            <MenuText
              icon={<History className="h-4 w-4" />}
              title={t("HEADER.HISTORY")}
              hint={t("HEADER.HISTORY_HINT")}
            />
          </DropdownMenuItem>
        </DropdownMenuGroup>
        {(canImport || canExport) && (
          <>
            <DropdownMenuSeparator />
            <DropdownMenuGroup>
              <DropdownMenuLabel className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">
                {t("HEADER.GROUP_MOVE")}
              </DropdownMenuLabel>
              {canImport && (
                <DropdownMenuItem
                  className={ITEM}
                  onSelect={() => runCommand(WORKBENCH_COMMANDS.IMPORT)}
                >
                  <MenuText
                    icon={<FileUp className="h-4 w-4" />}
                    title={t("HEADER.IMPORT")}
                    hint={t("HEADER.IMPORT_HINT")}
                  />
                </DropdownMenuItem>
              )}
              {canExport && (
                <DropdownMenuItem
                  className={ITEM}
                  onSelect={() => runCommand(WORKBENCH_COMMANDS.EXPORT)}
                >
                  <MenuText
                    icon={<FileDown className="h-4 w-4" />}
                    title={t("HEADER.EXPORT")}
                    hint={t("HEADER.EXPORT_HINT")}
                  />
                </DropdownMenuItem>
              )}
            </DropdownMenuGroup>
          </>
        )}
      </DropdownMenuContent>
    </DropdownMenu>
  );
};

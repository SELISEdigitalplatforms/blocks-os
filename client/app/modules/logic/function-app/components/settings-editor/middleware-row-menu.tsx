import { MoreHorizontal } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { useWorkbenchMenuStyle } from "@/modules/logic/function-app/components/workbench/parts/use-menu-style";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PHASE_KEYS } from "@/modules/logic/function-app/constants/phases";
import { MIDDLEWARE_PHASES, type MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

interface IMiddlewareRowMenuProps {
  name: string;
  phase: MiddlewarePhase;
  isFirst: boolean;
  isLast: boolean;
  disabled?: boolean;
  onMove: (delta: -1 | 1) => void;
  onMoveTo: (phase: MiddlewarePhase) => void;
  onOpenFile: () => void;
  onOpenSettings?: () => void;
}

/** ⋯ of a middleware row: move up / down, move to another phase, open its code or its settings. */
export const MiddlewareRowMenu = ({ name, phase, isFirst, isLast, disabled, onMove, onMoveTo, onOpenFile, onOpenSettings }: Readonly<IMiddlewareRowMenuProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const menu = useWorkbenchMenuStyle();
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button type="button" className="se-icon-btn" aria-label={t("SETTINGS_TAB.ROW_ACTIONS", { name })} disabled={disabled}>
          <MoreHorizontal size={14} aria-hidden />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" {...menu}>
        <DropdownMenuItem disabled={isFirst} onSelect={() => onMove(-1)}>
          {t("MIDDLEWARE.MOVE_UP")}
        </DropdownMenuItem>
        <DropdownMenuItem disabled={isLast} onSelect={() => onMove(1)}>
          {t("MIDDLEWARE.MOVE_DOWN")}
        </DropdownMenuItem>
        <DropdownMenuSub>
          <DropdownMenuSubTrigger>{t("SETTINGS_TAB.MOVE_TO_PHASE")}</DropdownMenuSubTrigger>
          <DropdownMenuSubContent {...menu}>
            {MIDDLEWARE_PHASES.filter((item) => item !== phase).map((item) => (
              <DropdownMenuItem key={item} onSelect={() => onMoveTo(item)}>
                {t(PHASE_KEYS[item])}
              </DropdownMenuItem>
            ))}
          </DropdownMenuSubContent>
        </DropdownMenuSub>
        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={onOpenFile}>{t("SETTINGS_TAB.OPEN_FILE")}</DropdownMenuItem>
        {onOpenSettings && <DropdownMenuItem onSelect={onOpenSettings}>{t("SETTINGS_TAB.OPEN_SETTINGS")}</DropdownMenuItem>}
      </DropdownMenuContent>
    </DropdownMenu>
  );
};

import { useState } from "react";
import { ChevronDown, Plus } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { useWorkbenchMenuStyle } from "@/modules/logic/function-app/components/workbench/parts/use-menu-style";
import { FUNCTION_APP_MODULE, MIDDLEWARE_NAME_PATTERN } from "@/modules/logic/function-app/constants/function-app.constant";

interface IAddMiddlewareMenuProps {
  /** Middleware that could join this list. */
  existing: string[];
  /** Names already taken (a new one must differ). */
  taken: ReadonlySet<string>;
  disabled?: boolean;
  onAdd: (name: string) => void;
  onCreate: (name: string) => void;
}

/** "+ Add middleware": one that exists but is not in this list, or a new one by name. */
export const AddMiddlewareMenu = ({ existing, taken, disabled, onAdd, onCreate }: Readonly<IAddMiddlewareMenuProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const menu = useWorkbenchMenuStyle();
  const [naming, setNaming] = useState(false);
  const [name, setName] = useState("");
  const clean = name.trim();
  const problem = () => {
    if (!clean) return null;
    if (!MIDDLEWARE_NAME_PATTERN.test(clean)) return t("NEW_FILE.BAD_NAME");
    return taken.has(clean) ? t("NEW_FILE.TAKEN") : null;
  };
  const error = problem();

  const create = () => {
    if (!clean || error) return;
    onCreate(clean);
    setName("");
    setNaming(false);
  };

  if (naming) {
    return (
      <div className="se-field">
        <div className="se-row">
          <input
            className="se-input se-mono max-w-xs"
            aria-label={t("SETTINGS_TAB.NEW_MIDDLEWARE_NAME")}
            placeholder={t("SETTINGS_TAB.NEW_MIDDLEWARE_NAME")}
            value={name}
            aria-invalid={!!error}
            onChange={(event) => setName(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === "Enter") create();
              if (event.key === "Escape") setNaming(false);
            }}
          />
          <button type="button" className="se-btn" disabled={!clean || !!error || disabled} onClick={create}>
            {t("SETTINGS_TAB.CREATE")}
          </button>
          <button type="button" className="se-btn" data-variant="secondary" onClick={() => setNaming(false)}>
            {t("common:CANCEL")}
          </button>
        </div>
        {error && <span className="se-err">{error}</span>}
      </div>
    );
  }

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button type="button" className="se-btn w-fit" disabled={disabled}>
          <Plus size={14} aria-hidden />
          <span>{t("SETTINGS_TAB.ADD_MIDDLEWARE")}</span>
          <ChevronDown size={12} aria-hidden />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" {...menu}>
        {existing.map((item) => (
          <DropdownMenuItem key={item} className="font-mono" onSelect={() => onAdd(item)}>
            {item}
          </DropdownMenuItem>
        ))}
        {existing.length > 0 && <DropdownMenuSeparator />}
        <DropdownMenuItem onSelect={() => setNaming(true)}>{t("SETTINGS_TAB.NEW_MIDDLEWARE")}</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
};

import { ChevronDown, Languages } from "lucide-react";
import { useT, useDocumentLanguage, useLanguagesStore } from "@seliseblocks/genesis-os";
import { useLanguageSwitcher } from "@seliseblocks/genesis-os/hooks";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { cn } from "@/lib/utils";

/**
 * The sidebar's language switcher, as in Blocks One (app-kit's `LanguageSelector`, `sidebar`
 * variant): a framed row with the language icon, the current language's name and a chevron,
 * opening upwards into a radio list with each language's code. The languages are genesis-os's,
 * loaded for the project, rather than Blocks One's fixed list.
 */
export function SidebarLanguageSelector({ className }: Readonly<{ className?: string }>) {
  const { t } = useT("genesis.shared");
  const { changeLanguage } = useLanguageSwitcher();
  const language = useDocumentLanguage();
  const languages = useLanguagesStore((state) => state.languages);
  const current = languages.find((lang) => lang.code === language);
  const languageName = current?.title ?? language?.toUpperCase() ?? "English";

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          type="button"
          aria-label={t("LANGUAGE_SELECTOR.CHANGE_LANGUAGE")}
          title={languageName}
          className={cn(
            "group relative inline-flex h-8 w-full min-w-0 shrink-0 items-center gap-1.5 rounded-sm bg-card px-2 text-[13px] font-medium text-high-emphasis shadow-surface-ring transition-colors hover:bg-surface-warm/70 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring data-[state=open]:bg-primary/[0.06] data-[state=open]:text-primary",
            className,
          )}
        >
          <Languages
            className="h-4 w-4 shrink-0 text-muted-foreground group-data-[state=open]:text-primary"
            aria-hidden
          />
          <span className="min-w-0 flex-1 truncate text-left">{languageName}</span>
          <ChevronDown
            className="h-3 w-3 shrink-0 text-muted-foreground motion-safe:transition-transform motion-safe:duration-150 group-data-[state=open]:rotate-180 group-data-[state=open]:text-primary"
            aria-hidden
          />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent
        align="end"
        side="top"
        sideOffset={8}
        collisionPadding={12}
        className="w-[var(--radix-dropdown-menu-trigger-width)] min-w-52 p-1.5 motion-reduce:animate-none"
      >
        <DropdownMenuRadioGroup value={language} onValueChange={changeLanguage}>
          {languages.map((lang) => {
            const isCurrent = lang.code === language;
            return (
              <DropdownMenuRadioItem
                key={lang.code}
                value={lang.code}
                lang={lang.code}
                className={cn(
                  "min-h-10 gap-3 py-2 pr-2.5 text-[13px] text-high-emphasis",
                  isCurrent &&
                    "bg-primary/[0.08] font-medium text-primary focus:bg-primary/[0.12] focus:text-primary",
                )}
              >
                <span className="flex-1">{lang.title}</span>
                <span
                  aria-hidden
                  className="text-[10px] uppercase tracking-wide text-muted-foreground"
                >
                  {lang.code}
                </span>
              </DropdownMenuRadioItem>
            );
          })}
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

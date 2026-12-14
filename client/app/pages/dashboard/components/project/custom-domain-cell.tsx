import { useState } from "react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { displayHost } from "../custom-domain/custom-domains";
import { useT } from "@seliseblocks/genesis-os";

/** Domains shown before the "+N more" pill. */
const COLLAPSED_COUNT = 2;

interface CustomDomainCellProps {
  /** The repository's custom domains as stored, primary first. */
  domains: string[];
  onSet: () => void;
}

/**
 * The Repositories table's Custom domains cell (T1–T4): "Set" without a domain; otherwise each
 * domain as a link, the first marked "Primary" when there are several, and past two a pill that
 * expands the rest. Expansion is local to the row: it resets when the table remounts on refetch.
 */
export const CustomDomainCell = ({ domains, onSet }: CustomDomainCellProps) => {
  const { t } = useT("os.dashboard");
  const [expanded, setExpanded] = useState(false);

  if (domains.length === 0) {
    return (
      <Button variant="outline" size="xxs" onClick={onSet}>
        <span className="px-2">{t("REPO_TABLE.SET")}</span>
      </Button>
    );
  }

  const hidden = domains.slice(COLLAPSED_COUNT);
  const visible = expanded ? domains : domains.slice(0, COLLAPSED_COUNT);
  const toggle = (
    <Button
      variant="outline"
      size="xxs"
      className="rounded-full"
      aria-expanded={expanded}
      onClick={() => setExpanded((value) => !value)}
    >
      {expanded
        ? t("CUSTOM_DOMAIN_CELL.SHOW_LESS")
        : t("CUSTOM_DOMAIN_CELL.MORE", { count: hidden.length })}
    </Button>
  );

  return (
    <ul className="flex flex-col items-start gap-1.5">
      {visible.map((domain, index) => {
        const host = displayHost(domain);
        return (
          <li key={domain} className="flex flex-wrap items-center gap-2">
            <a
              href={`https://${host}`}
              target="_blank"
              rel="noopener noreferrer"
              className="break-all text-sm text-primary hover:underline"
            >
              {host}
            </a>
            {index === 0 && domains.length > 1 && (
              <Badge variant="info" className="rounded-full py-0.5">
                {t("CUSTOM_DOMAIN_CELL.PRIMARY")}
              </Badge>
            )}
          </li>
        );
      })}
      {hidden.length > 0 && (
        <li>
          {expanded ? (
            toggle
          ) : (
            <Tooltip>
              <TooltipTrigger asChild>{toggle}</TooltipTrigger>
              <TooltipContent>{hidden.map(displayHost).join(", ")}</TooltipContent>
            </Tooltip>
          )}
        </li>
      )}
    </ul>
  );
};

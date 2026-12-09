import { useState } from "react";
import { Info, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";

import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { getGlossarySpellingHint } from "@/modules/localization/components/glossary/glossary-term-popover";
import { GlossaryMatch } from "@/modules/localization/models/glossary-match";

const LOCALIZATION_GLOSSARY_MODULE = "localization.glossary";

/** At most this many terms get a line; more would crowd the field. */
export const MAX_SOURCE_SPELLING_HINTS = 3;

export interface SourceSpellingFix {
  /** `${glossaryId}\u0000${spelling}`: one line per term spelling. */
  id: string;
  /** How the source writes it (the first such place). */
  surface: string;
  /** The glossary spelling. */
  spelling: string;
  /** Every place in the source with another spelling of the term, in text order. */
  spans: { start: number; length: number }[];
}

/**
 * The Approved glossary terms the source text spells another way than the glossary, one entry per
 * term (`getGlossarySpellingHint`: any difference for Keep terms, only spacing for the others).
 * Only matches whose offsets still point at their surface in `text` are used.
 */
export const getSourceSpellingFixes = (
  text: string,
  matches: GlossaryMatch[],
): SourceSpellingFix[] => {
  const fixes = new Map<string, SourceSpellingFix>();
  for (const match of [...matches].sort((a, b) => a.start - b.start)) {
    if (match.status !== "approved") continue;
    if (text.slice(match.start, match.start + match.length) !== match.surface) continue;
    const spelling = getGlossarySpellingHint(match);
    if (!spelling) continue;
    const id = `${match.glossary.itemId}\u0000${spelling}`;
    const fix = fixes.get(id) ?? { id, surface: match.surface, spelling, spans: [] };
    fix.spans.push({ start: match.start, length: match.length });
    fixes.set(id, fix);
  }
  return [...fixes.values()];
};

/** The text with every place of the fix written in the glossary spelling. */
export const applySourceSpellingFix = (text: string, fix: SourceSpellingFix): string =>
  [...fix.spans]
    .sort((a, b) => b.start - a.start)
    .reduce(
      (result, { start, length }) =>
        result.slice(0, start) + fix.spelling + result.slice(start + length),
      text,
    );

interface SourceSpellingHintProps {
  /** The source text as it is now. */
  text: string;
  /** The glossary matches of exactly this text (stale matches must not be passed). */
  matches: GlossaryMatch[];
  /** Writes the fixed source text into the field. */
  onReplace: (text: string) => void;
  disabled?: boolean;
  className?: string;
}

/**
 * Under the source field: a glossary term written another way than the glossary ("reg doc
 * portal" for "RegDocPortal"). The translations already use the glossary spelling; this offers
 * the same for the source. Information only: it never blocks saving and never changes the
 * text unless the user chooses Use. Dismissed lines stay hidden while the editor is open.
 */
export const SourceSpellingHint = ({
  text,
  matches,
  onReplace,
  disabled = false,
  className,
}: Readonly<SourceSpellingHintProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const [dismissed, setDismissed] = useState<ReadonlySet<string>>(() => new Set());
  const fixes = getSourceSpellingFixes(text, matches)
    .filter((fix) => !dismissed.has(fix.id))
    .slice(0, MAX_SOURCE_SPELLING_HINTS);
  if (fixes.length === 0) return null;

  return (
    <ul className={cn("mt-2 space-y-1.5", className)} data-testid="source-spelling-hint">
      {fixes.map((fix) => (
        <li key={fix.id} className="flex items-start gap-2 text-xs text-medium-emphasis">
          <Info className="mt-0.5 h-3.5 w-3.5 shrink-0 text-primary" aria-hidden="true" />
          <p className="min-w-0 flex-1 break-words pt-px">
            {t("SOURCE_SPELLING_HINT.MESSAGE", { surface: fix.surface, spelling: fix.spelling })}
          </p>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="h-6 shrink-0 bg-background px-2 text-xs"
            disabled={disabled}
            onClick={(event) => {
              event.stopPropagation();
              onReplace(applySourceSpellingFix(text, fix));
            }}
          >
            {t("SOURCE_SPELLING_HINT.USE", { spelling: fix.spelling })}
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="h-6 w-6 shrink-0 p-0 text-low-emphasis hover:text-high-emphasis"
            aria-label={t("SOURCE_SPELLING_HINT.DISMISS", { surface: fix.surface })}
            onClick={(event) => {
              event.stopPropagation();
              setDismissed((current) => new Set(current).add(fix.id));
            }}
          >
            <X className="h-3.5 w-3.5" aria-hidden="true" />
          </Button>
        </li>
      ))}
    </ul>
  );
};

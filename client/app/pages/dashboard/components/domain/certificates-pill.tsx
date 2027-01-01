import { useMemo, useRef, useState } from "react";
import { ArrowRight, ChevronDown, TriangleAlert } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { cn } from "@/lib/utils";
import type { IDomainCertificateItem } from "@/models/domain-certificate.model";
import { CERTIFICATE_POPOVER_WIDTH } from "./certificate-lock";
import { CertificateStateIcon, CopyDetailsButton } from "./certificate-popover";
import {
  NOTE_TONE_CLASS,
  PILL_TONE_CLASS,
  attentionCopyText,
  attentionRows,
  attentionTone,
  rowStateText,
  rowSubtitle,
  toneOf,
  type AttentionRow,
} from "./certificate-state";

/** Where a domain's row is in the table as it is filtered now. */
export interface RowLocation {
  /** 1-based page the row is on, or would be on once a search hiding it is cleared. */
  page: number;
  /** Whether the row is on the page shown now. */
  isOnCurrentPage: boolean;
}

const PULSE_TONE_CLASS = { amber: "bg-warning-300", red: "bg-red-200" } as const;
const ROW_TEXT_TONE_CLASS = {
  amber: "text-warning-700",
  red: "text-red-800 dark:text-red-400",
} as const;

interface CertificatesPillProps {
  items: IDomainCertificateItem[];
  tenantId: string;
  /** Asked when the list opens, so "Show on page {n}" matches the table at that moment. */
  locate: (domain: string) => RowLocation | null;
  /** Moves the table to the domain's row and opens its lock. */
  onShow: (domain: string) => void;
}

/**
 * "{count} certificates need attention" next to Add Domain, over every page of the table, with the
 * list of those certificates. Not shown while nothing needs attention (spec #340 §4).
 */
export const CertificatesPill = ({ items, tenantId, locate, onShow }: CertificatesPillProps) => {
  const { t } = useT("os.dashboard");
  const rows = useMemo(() => attentionRows(items), [items]);
  const [open, setOpen] = useState(false);
  const [locations, setLocations] = useState<Map<string, RowLocation | null>>(new Map());
  // "Show" hands focus to the row's popover, so the list must not pull it back to the pill on close.
  const showing = useRef(false);

  if (rows.length === 0) return null;

  const tone = attentionTone(rows);

  const handleOpenChange = (next: boolean) => {
    if (next) setLocations(new Map(rows.map((row) => [row.host, locate(row.domains[0])])));
    setOpen(next);
  };

  const handleShow = (row: AttentionRow) => {
    showing.current = true;
    setOpen(false);
    onShow(row.domains[0]);
  };

  return (
    <Popover open={open} onOpenChange={handleOpenChange}>
      <span className="relative inline-flex">
        {/* Pulses 3 times when the pill first appears; the span outlives refetches, so it does not repeat. */}
        <span
          aria-hidden
          data-testid="certificates-pill-pulse"
          className={cn(
            "pointer-events-none absolute inset-0 rounded-sm animate-ping [animation-iteration-count:3] motion-reduce:hidden",
            PULSE_TONE_CLASS[tone],
          )}
        />
        <PopoverTrigger asChild>
          <Button
            type="button"
            variant="outline"
            data-tone={tone}
            className={cn(
              "relative h-auto min-h-10 gap-1.5 whitespace-normal py-2 text-left font-bold",
              PILL_TONE_CLASS[tone],
            )}
          >
            <TriangleAlert aria-hidden className="h-4 w-4 shrink-0" />
            {t("DOMAIN_CERTIFICATES.PILL", { count: rows.length })}
            <ChevronDown aria-hidden className="h-4 w-4 shrink-0" />
          </Button>
        </PopoverTrigger>
      </span>
      <PopoverContent
        align="end"
        aria-label={t("DOMAIN_CERTIFICATES.LIST_LABEL")}
        className={cn(CERTIFICATE_POPOVER_WIDTH, "p-4 text-[13px]")}
        onCloseAutoFocus={(event) => {
          if (!showing.current) return;
          showing.current = false;
          event.preventDefault();
        }}
      >
        <h3 className="text-[15px] font-bold">
          {t("DOMAIN_CERTIFICATES.LIST_TITLE", { count: rows.length })}
        </h3>
        <ul className="mt-2">
          {rows.map((row) => {
            const location = locations.get(row.host);
            const onOtherPage = location != null && !location.isOnCurrentPage;
            const rowTone = toneOf(row.certificate.state) === "red" ? "red" : "amber";
            return (
              <li key={row.host} className="flex items-start gap-2.5 border-t border-border py-2.5">
                <span className="pt-px">
                  <CertificateStateIcon state={row.certificate.state} />
                </span>
                <div className="min-w-0 flex-1">
                  <div className="break-all font-bold">{row.host}</div>
                  <div className="text-medium-emphasis">{rowSubtitle(row)}</div>
                  <div className={cn("font-semibold", ROW_TEXT_TONE_CLASS[rowTone])}>
                    {rowStateText(row.certificate)}
                  </div>
                </div>
                <Button
                  type="button"
                  variant="link"
                  className="ml-1.5 h-auto shrink-0 gap-1 p-0 text-[13px] font-bold"
                  aria-label={
                    onOtherPage
                      ? t("DOMAIN_CERTIFICATES.SHOW_ON_PAGE_LABEL", {
                          page: location.page,
                          host: row.host,
                        })
                      : t("DOMAIN_CERTIFICATES.SHOW_LABEL", { host: row.host })
                  }
                  onClick={() => handleShow(row)}
                >
                  {onOtherPage
                    ? t("DOMAIN_CERTIFICATES.SHOW_ON_PAGE", { page: location.page })
                    : t("DOMAIN_CERTIFICATES.SHOW")}
                  <ArrowRight aria-hidden className="h-3 w-3" />
                </Button>
              </li>
            );
          })}
        </ul>
        <p className={cn("mb-3 mt-1 rounded-md p-3 text-sm", NOTE_TONE_CLASS[tone])}>
          {t("DOMAIN_CERTIFICATES.LIST_NOTE", { count: rows.length })}
        </p>
        <CopyDetailsButton text={attentionCopyText(tenantId, rows)} />
      </PopoverContent>
    </Popover>
  );
};

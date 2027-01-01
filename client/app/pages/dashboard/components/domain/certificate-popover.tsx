import { useEffect, useState, type ReactNode } from "react";
import { Check, CircleCheck, CircleHelp, CircleX, Clock, Copy, LoaderCircle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { relativeTimeFromNow } from "@/lib/ui-locale";
import type {
  CertificateState,
  IDomainCertificate,
  IDomainCertificateItem,
} from "@/models/domain-certificate.model";
import { copyText } from "../onboard/copy-text";
import {
  NOTE_TONE_CLASS,
  displayHost,
  formatCertificateDateTime,
  headlineText,
  itemCheckedAt,
  itemCopyText,
  noteText,
  reasonText,
  toneOf,
} from "./certificate-state";

const I18N_MODULE = "os.dashboard";

const STATE_ICON: Record<CertificateState, { icon: typeof CircleCheck; className: string }> = {
  valid: { icon: CircleCheck, className: "text-green-800" },
  expiring: { icon: Clock, className: "text-warning-700" },
  expired: { icon: CircleX, className: "text-red-800 dark:text-red-400" },
  invalid: { icon: CircleX, className: "text-red-800 dark:text-red-400" },
  unknown: { icon: CircleHelp, className: "text-medium-emphasis" },
};

/** The state's icon in its colour, used by the popover blocks and the pill's rows. */
export const CertificateStateIcon = ({ state }: { state: CertificateState }) => {
  const { icon: Icon, className } = STATE_ICON[state];
  return <Icon aria-hidden className={cn("h-4 w-4 shrink-0", className)} />;
};

/** An outline button that puts the support details on the clipboard and says so for a moment. */
export const CopyDetailsButton = ({ text }: { text: string }) => {
  const { t } = useT(I18N_MODULE);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    if (!copied) return;
    const timer = setTimeout(() => setCopied(false), 1500);
    return () => clearTimeout(timer);
  }, [copied]);

  const handleCopy = async () => {
    if (await copyText(text)) setCopied(true);
  };

  return (
    <Button type="button" variant="outline" size="sm" className="gap-1.5 px-3" onClick={handleCopy}>
      {copied ? (
        <Check aria-hidden className="h-4 w-4 text-green-800" />
      ) : (
        <Copy aria-hidden className="h-4 w-4" />
      )}
      <span aria-live="polite">
        {copied ? t("DOMAIN_CERTIFICATES.DETAILS_COPIED") : t("DOMAIN_CERTIFICATES.COPY_DETAILS")}
      </span>
    </Button>
  );
};

const Definition = ({ term, children }: { term: string; children: ReactNode }) => (
  <>
    <dt className="text-medium-emphasis">{term}</dt>
    <dd className="m-0 break-words">{children}</dd>
  </>
);

const CertificateBlock = ({
  title,
  certificate,
  className,
}: {
  title: string;
  certificate: IDomainCertificate;
  className?: string;
}) => {
  const { t } = useT(I18N_MODULE);
  const { state, expiresAt, issuer, servedFor, problem } = certificate;

  return (
    <section className={className} data-testid="certificate-block">
      <h4 className="mb-1 text-[11px] font-bold uppercase tracking-wide text-medium-emphasis">
        {title}
      </h4>
      <p className={cn("flex items-center gap-2 text-sm font-bold", STATE_ICON[state].className)}>
        <CertificateStateIcon state={state} />
        {headlineText(certificate)}
      </p>
      <p className="mb-2 ml-6 mt-0.5 break-all text-[13px] text-medium-emphasis">
        {certificate.host}
      </p>
      <dl className="ml-6 grid grid-cols-[5.25rem_minmax(0,1fr)] gap-y-1 text-[13px]">
        {state === "unknown" ? (
          <Definition term={t("DOMAIN_CERTIFICATES.LABEL_REASON")}>
            {reasonText(certificate)}
          </Definition>
        ) : (
          <>
            {expiresAt && (
              <Definition
                term={
                  state === "expired"
                    ? t("DOMAIN_CERTIFICATES.LABEL_EXPIRED")
                    : t("DOMAIN_CERTIFICATES.LABEL_EXPIRES")
                }
              >
                {formatCertificateDateTime(expiresAt)}
              </Definition>
            )}
            {problem === "name_mismatch" && servedFor && servedFor.length > 0 && (
              <Definition term={t("DOMAIN_CERTIFICATES.LABEL_SERVED_FOR")}>
                {servedFor.join(", ")}
              </Definition>
            )}
            {issuer && (
              <Definition term={t("DOMAIN_CERTIFICATES.LABEL_ISSUED_BY")}>{issuer}</Definition>
            )}
            {state === "valid" && (
              <Definition term={t("DOMAIN_CERTIFICATES.LABEL_RENEWAL")}>
                {t("DOMAIN_CERTIFICATES.RENEWAL_AUTOMATIC")}
              </Definition>
            )}
          </>
        )}
      </dl>
    </section>
  );
};

const PopoverHeader = ({ domain }: { domain: string }) => {
  const { t } = useT(I18N_MODULE);
  return (
    <div className="mb-3 flex items-baseline justify-between gap-2">
      <h3 className="text-[15px] font-bold">{t("DOMAIN_CERTIFICATES.TITLE")}</h3>
      <span className="break-all text-right text-[13px] text-medium-emphasis">
        {displayHost(domain)}
      </span>
    </div>
  );
};

interface CertificatePopoverBodyProps {
  item: IDomainCertificateItem;
  tenantId: string;
  isChecking: boolean;
  onCheckAgain: () => void;
}

/**
 * Both certificates of one domain, the domain's first; the note box only when something needs
 * action; then Copy details and "Checked … · Check again" (spec #340 §4, canvas "lock clicked").
 */
export const CertificatePopoverBody = ({
  item,
  tenantId,
  isChecking,
  onCheckAgain,
}: CertificatePopoverBodyProps) => {
  const { t } = useT(I18N_MODULE);
  const note = noteText(item);
  const tone = toneOf(item.state);

  return (
    <div>
      <PopoverHeader domain={item.domain} />
      <CertificateBlock
        title={t("DOMAIN_CERTIFICATES.DOMAIN_CERTIFICATE")}
        certificate={item.domainCertificate}
      />
      <CertificateBlock
        title={t("DOMAIN_CERTIFICATES.API_DOMAIN_CERTIFICATE")}
        certificate={item.apiCertificate}
        className="mt-3 border-t border-border pt-3"
      />
      {note && tone !== "grey" && (
        <p
          className={cn("mt-3 rounded-md p-3 text-sm", NOTE_TONE_CLASS[tone])}
          data-testid="certificate-note"
        >
          {note}
        </p>
      )}
      <div className="mt-3 flex flex-wrap items-center justify-between gap-2">
        <CopyDetailsButton text={itemCopyText(tenantId, item)} />
        <span className="inline-flex flex-wrap items-center gap-1.5 text-xs text-medium-emphasis">
          <span>
            {t("DOMAIN_CERTIFICATES.CHECKED", {
              time: relativeTimeFromNow(new Date(itemCheckedAt(item)), undefined, { strict: true }),
            })}
          </span>
          <span aria-hidden>·</span>
          {isChecking ? (
            <output className="inline-flex items-center gap-1">
              <LoaderCircle
                aria-hidden
                className="h-3.5 w-3.5 animate-spin motion-reduce:animate-none"
              />
              {t("DOMAIN_CERTIFICATES.CHECKING")}
            </output>
          ) : (
            <Button
              type="button"
              variant="link"
              size="sm"
              className="h-auto p-0 text-xs font-bold"
              onClick={onCheckAgain}
            >
              {t("DOMAIN_CERTIFICATES.CHECK_AGAIN")}
            </Button>
          )}
        </span>
      </div>
    </div>
  );
};

/** The popover when the certificates could not be loaded at all: grey lock, one plain sentence. */
export const CertificatePopoverUnavailable = ({ domain }: { domain: string }) => {
  const { t } = useT(I18N_MODULE);
  return (
    <div>
      <PopoverHeader domain={domain} />
      <p className="text-sm">{t("DOMAIN_CERTIFICATES.UNAVAILABLE")}</p>
    </div>
  );
};

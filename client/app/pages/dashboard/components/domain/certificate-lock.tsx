import { Lock, LoaderCircle } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { cn } from "@/lib/utils";
import { useProjectTenantId } from "@/hooks/use-domain-setup";
import { useRecheckDomainCertificates } from "@/hooks/use-domain-certificates";
import type { IDomainCertificateItem } from "@/models/domain-certificate.model";
import { CertificatePopoverBody, CertificatePopoverUnavailable } from "./certificate-popover";
import { LOCK_TONE_CLASS, displayHost, lockLabel, toneOf } from "./certificate-state";

/** Where the certificates of the project stand, as the Domains table needs it. */
export type CertificatesView =
  | { status: "idle" }
  | { status: "pending" }
  | { status: "error" }
  | { status: "ready"; byDomain: Map<string, IDomainCertificateItem> };

/** The popover width shared with the pill's list: 25rem, never wider than the screen. */
export const CERTIFICATE_POPOVER_WIDTH = "w-[min(25rem,calc(100vw-2rem))]";

interface CertificateLockProps {
  /** The domain as stored on the project. */
  domain: string;
  /** The domain's certificates, or undefined when they could not be loaded. */
  item: IDomainCertificateItem | undefined;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

/** The lock after a verified custom domain, tinted by the worse of its two certificates. */
export const CertificateLock = ({ domain, item, open, onOpenChange }: CertificateLockProps) => {
  const { t } = useT("os.dashboard");
  const { tenantId } = useProjectTenantId();
  const recheck = useRecheckDomainCertificates();
  const host = displayHost(domain);
  const tone = item ? toneOf(item.state) : "grey";

  return (
    <Popover open={open} onOpenChange={onOpenChange}>
      <PopoverTrigger asChild>
        <Button
          type="button"
          variant="ghost"
          size="icon"
          aria-label={lockLabel(host, item)}
          className={cn("h-8 w-8 shrink-0", LOCK_TONE_CLASS[tone])}
          data-tone={tone}
        >
          <Lock aria-hidden className="h-4 w-4" />
        </Button>
      </PopoverTrigger>
      <PopoverContent
        align="start"
        aria-label={t("DOMAIN_CERTIFICATES.POPOVER_LABEL", { host })}
        className={cn(CERTIFICATE_POPOVER_WIDTH, "p-4")}
      >
        {item ? (
          <CertificatePopoverBody
            item={item}
            tenantId={tenantId ?? ""}
            isChecking={recheck.isPending}
            onCheckAgain={() => recheck.mutate(domain)}
          />
        ) : (
          <CertificatePopoverUnavailable domain={domain} />
        )}
      </PopoverContent>
    </Popover>
  );
};

/** Shown instead of the lock while the first answer is on its way; decorative, not a button. */
export const CertificateLockPending = () => (
  <LoaderCircle
    aria-hidden
    data-testid="certificate-lock-pending"
    className="h-4 w-4 shrink-0 animate-spin text-muted-foreground motion-reduce:animate-none"
  />
);

import { tStatic } from "@seliseblocks/genesis-os";
import { formatUiDate, uiDateLocale, type UiDateFormat } from "@/lib/ui-locale";
import type { IDomain } from "@/models/project.model";
import type {
  CertificateState,
  IDomainCertificate,
  IDomainCertificateItem,
  IDomainCertificatesResponse,
} from "@/models/domain-certificate.model";

/**
 * The rules behind the Domains section's certificate locks, popovers and header pill (spec #340 §4,
 * §6.4): tones, ranks, the attention list and the plain-text lines Copy details puts on the clipboard.
 */

const I18N_MODULE = "os.dashboard";
const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(I18N_MODULE, `DOMAIN_CERTIFICATES.${key}`, options);

export type CertificateTone = "grey" | "amber" | "red";
export type AttentionTone = Exclude<CertificateTone, "grey">;
export type CertificateKind = "domain" | "api";

/** Lock button colours: the Badge `warning` and `error` colours, grey otherwise. */
export const LOCK_TONE_CLASS: Record<CertificateTone, string> = {
  grey: "text-muted-foreground",
  amber: "bg-warning-100 text-warning-700",
  red: "bg-red-100 text-red-800",
};

export const NOTE_TONE_CLASS: Record<AttentionTone, string> = {
  amber: "bg-warning-100 text-warning-700",
  red: "bg-red-100 text-red-800",
};

export const PILL_TONE_CLASS: Record<AttentionTone, string> = {
  amber: "border-warning-300 bg-warning-100 text-warning-700",
  red: "border-red-200 bg-red-100 text-red-800",
};

export const toneOf = (state: CertificateState): CertificateTone => {
  if (state === "expiring") return "amber";
  if (state === "expired" || state === "invalid") return "red";
  return "grey";
};

/** Whether a certificate in this state is counted by the pill and listed in it. */
export const needsAttention = (state: CertificateState) => toneOf(state) !== "grey";

const RANK: Record<CertificateState, number> = {
  valid: 0,
  unknown: 1,
  expiring: 2,
  expired: 3,
  invalid: 3,
};

/** The item state: expired = invalid > expiring > unknown > valid, the domain certificate's on a tie (§6.4). */
export const worseState = (domain: CertificateState, api: CertificateState): CertificateState =>
  RANK[api] > RANK[domain] ? api : domain;

/** The certificate the item's state comes from, which the note box speaks about. */
export const worseCertificate = (
  item: IDomainCertificateItem,
): { kind: CertificateKind; certificate: IDomainCertificate } =>
  RANK[item.apiCertificate.state] > RANK[item.domainCertificate.state]
    ? { kind: "api", certificate: item.apiCertificate }
    : { kind: "domain", certificate: item.domainCertificate };

/** Rows the client expects a lock on: verified, and not a platform subdomain. */
export const isCheckableDomain = (domain: IDomain) =>
  domain.isDomainVerified && domain.domainType !== "PlatformSubdomain";

/** The host as shown: the stored domain without its scheme or a trailing slash. */
export const displayHost = (domain: string) => {
  let host = domain.trim().replace(/^https?:\/\//i, "");
  while (host.endsWith("/")) host = host.slice(0, -1);
  return host;
};

/**
 * "Check again" answers for one domain. Its entry is replaced, and the fresh API certificate is also
 * copied into every other entry with the same API host, whose item state is worked out again (Q6: B).
 */
export const applyRecheck = (
  current: IDomainCertificatesResponse,
  fresh: IDomainCertificatesResponse,
): IDomainCertificatesResponse => {
  const updated = fresh.domains[0];
  if (!updated) return current;

  const apiHost = updated.apiCertificate.host;
  return {
    ...current,
    warningDays: fresh.warningDays,
    domains: current.domains.map((item) => {
      if (item.domain === updated.domain) return updated;
      if (item.apiCertificate.host !== apiHost) return item;
      return {
        ...item,
        apiCertificate: updated.apiCertificate,
        state: worseState(item.domainCertificate.state, updated.apiCertificate.state),
      };
    }),
  };
};

// ─── Attention list ──────────────────────────────────────────────────────────

export interface AttentionRow {
  host: string;
  kind: CertificateKind;
  certificate: IDomainCertificate;
  /** The stored domains this certificate belongs to, in the project's order. */
  domains: string[];
}

const expiryTime = (certificate: IDomainCertificate) =>
  certificate.expiresAt ? new Date(certificate.expiresAt).getTime() : Number.POSITIVE_INFINITY;

const compareRows = (a: AttentionRow, b: AttentionRow) => {
  const redA = toneOf(a.certificate.state) === "red";
  const redB = toneOf(b.certificate.state) === "red";
  if (redA !== redB) return redA ? -1 : 1;
  return expiryTime(a.certificate) - expiryTime(b.certificate) || a.host.localeCompare(b.host);
};

/**
 * Each certificate that needs attention once, by host: an API host shared by several domains is one
 * row naming all of them. Expired and invalid first, then expiring, each by expiry and then host.
 */
export const attentionRows = (items: IDomainCertificateItem[]): AttentionRow[] => {
  const byHost = new Map<string, AttentionRow>();
  for (const item of items) {
    const certificates: [CertificateKind, IDomainCertificate][] = [
      ["domain", item.domainCertificate],
      ["api", item.apiCertificate],
    ];
    for (const [kind, certificate] of certificates) {
      if (!needsAttention(certificate.state)) continue;
      const row = byHost.get(certificate.host);
      if (!row) {
        byHost.set(certificate.host, {
          host: certificate.host,
          kind,
          certificate,
          domains: [item.domain],
        });
      } else if (!row.domains.includes(item.domain)) {
        row.domains.push(item.domain);
      }
    }
  }
  return [...byHost.values()].sort(compareRows);
};

/** Amber while every listed certificate only expires soon; red once one has expired or is not valid. */
export const attentionTone = (rows: AttentionRow[]): AttentionTone =>
  rows.some((row) => toneOf(row.certificate.state) === "red") ? "red" : "amber";

// ─── Text ────────────────────────────────────────────────────────────────────

const DATE_TIME_FORMAT: UiDateFormat = {
  intl: {
    year: "numeric",
    month: "short",
    day: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    hourCycle: "h23",
    timeZone: "UTC",
    timeZoneName: "short",
  },
  englishLocale: "en-US",
};

const DATE_FORMAT: UiDateFormat = {
  intl: { year: "numeric", month: "short", day: "numeric", timeZone: "UTC" },
  englishLocale: "en-US",
};

/** "Dec 14, 2026, 06:40 UTC" in English. */
export const formatCertificateDateTime = (iso: string) =>
  formatUiDate(new Date(iso), DATE_TIME_FORMAT);

/** "Dec 14, 2026" in English: the note boxes and the pill's rows. */
export const formatCertificateDate = (iso: string) => formatUiDate(new Date(iso), DATE_FORMAT);

/** "a", "a and b", "a, b and c" in the UI language. */
export const joinList = (values: string[]) =>
  new Intl.ListFormat(uiDateLocale(), { style: "long", type: "conjunction" }).format(values);

/** "domain" or "API domain", the words of the block titles. */
export const whichText = (kind: CertificateKind) =>
  t(kind === "api" ? "WHICH_API" : "WHICH_DOMAIN");

/** The block title of a certificate in the pill's list: "Domain certificate" or "API domain of a and b". */
export const rowSubtitle = (row: AttentionRow) =>
  row.kind === "api"
    ? t("API_DOMAIN_OF", { domains: joinList(row.domains.map(displayHost)) })
    : t("DOMAIN_CERTIFICATE");

/** The state headline of a popover block. */
export const headlineText = (certificate: IDomainCertificate) => {
  switch (certificate.state) {
    case "valid":
      return t("STATE_VALID");
    case "expiring":
      return certificate.daysRemaining === 0
        ? t("STATE_EXPIRES_TODAY")
        : t("STATE_EXPIRES_IN", { count: certificate.daysRemaining ?? 0 });
    case "expired":
      return t("STATE_EXPIRED");
    case "invalid":
      if (certificate.problem === "untrusted") return t("STATE_UNTRUSTED");
      if (certificate.problem === "not_yet_valid") return t("STATE_NOT_YET_VALID");
      return t("STATE_NAME_MISMATCH");
    default:
      return t("STATE_UNKNOWN");
  }
};

/** The state line of a row in the pill's list: the expiry with its date, or the headline. */
export const rowStateText = (certificate: IDomainCertificate) => {
  const date = certificate.expiresAt ? formatCertificateDate(certificate.expiresAt) : "";
  if (certificate.state === "expired") return t("ROW_EXPIRED", { date });
  if (certificate.state === "expiring") {
    return certificate.daysRemaining === 0
      ? t("ROW_EXPIRES_TODAY", { date })
      : t("ROW_EXPIRES_IN", { count: certificate.daysRemaining ?? 0, date });
  }
  return headlineText(certificate);
};

export const reasonText = (certificate: IDomainCertificate) => {
  switch (certificate.problem) {
    case "timeout":
      return t("REASON_TIMEOUT");
    case "refused":
      return t("REASON_REFUSED");
    case "dns":
      return t("REASON_DNS");
    case "not_public":
      return t("REASON_NOT_PUBLIC");
    default:
      return t("REASON_HANDSHAKE_FAILED");
  }
};

/** The note box of a lock's popover, from the worse certificate; null when the item needs no action. */
export const noteText = (item: IDomainCertificateItem): string | null => {
  const { kind, certificate } = worseCertificate(item);
  const which = whichText(kind);
  switch (certificate.state) {
    case "expiring":
      return t("NOTE_EXPIRING", {
        which,
        date: certificate.expiresAt ? formatCertificateDate(certificate.expiresAt) : "",
      });
    case "expired":
      return t("NOTE_EXPIRED", {
        which,
        impact: t(kind === "api" ? "IMPACT_API" : "IMPACT_DOMAIN"),
      });
    case "invalid":
      return t("NOTE_INVALID");
    default:
      return null;
  }
};

const copyKey = (certificate: IDomainCertificate) => {
  switch (certificate.state) {
    case "valid":
      return "COPY_VALID";
    case "expiring":
      return certificate.daysRemaining === 0 ? "COPY_EXPIRES_TODAY" : "COPY_EXPIRES_IN";
    case "expired":
      return "COPY_EXPIRED";
    case "invalid":
      if (certificate.problem === "untrusted") return "COPY_UNTRUSTED";
      if (certificate.problem === "not_yet_valid") return "COPY_NOT_YET_VALID";
      return "COPY_NAME_MISMATCH";
    default:
      return "COPY_UNKNOWN";
  }
};

/** One Copy details line: "app.example.com: domain certificate app.example.com expires in 4 days (…), …". */
export const copyLine = (
  domains: string[],
  kind: CertificateKind,
  certificate: IDomainCertificate,
) =>
  t(copyKey(certificate), {
    domain: joinList(domains.map(displayHost)),
    which: whichText(kind),
    host: certificate.host,
    count: certificate.daysRemaining ?? 0,
    date: certificate.expiresAt ? formatCertificateDateTime(certificate.expiresAt) : "",
    issuer: certificate.issuer ?? "—",
    names: (certificate.servedFor ?? []).join(", "),
    reason: reasonText(certificate),
    checked: formatCertificateDateTime(certificate.checkedAt),
  });

/** Copy details for one lock's popover: the project, then both certificates of the domain. */
export const itemCopyText = (tenantId: string, item: IDomainCertificateItem) =>
  [
    t("COPY_PROJECT", { id: tenantId }),
    copyLine([item.domain], "domain", item.domainCertificate),
    copyLine([item.domain], "api", item.apiCertificate),
  ].join("\n");

/** Copy details for the pill's list: the project, then every listed certificate. */
export const attentionCopyText = (tenantId: string, rows: AttentionRow[]) =>
  [
    t("COPY_PROJECT", { id: tenantId }),
    ...rows.map((row) => copyLine(row.domains, row.kind, row.certificate)),
  ].join("\n");

/** "Checked" uses the older of the two checks, so the popover never looks fresher than it is. */
export const itemCheckedAt = (item: IDomainCertificateItem) =>
  new Date(item.domainCertificate.checkedAt).getTime() <=
  new Date(item.apiCertificate.checkedAt).getTime()
    ? item.domainCertificate.checkedAt
    : item.apiCertificate.checkedAt;

/** The lock's accessible name: the domain and the state, so it never rests on colour alone. */
export const lockLabel = (host: string, item: IDomainCertificateItem | undefined) => {
  if (!item) return t("LOCK_UNAVAILABLE", { host });
  const { kind, certificate } = worseCertificate(item);
  const which = whichText(kind);
  switch (item.state) {
    case "valid":
      return t("LOCK_VALID", { host });
    case "expiring":
      return certificate.daysRemaining === 0
        ? t("LOCK_EXPIRES_TODAY", { host, which })
        : t("LOCK_EXPIRES_IN", { host, which, count: certificate.daysRemaining ?? 0 });
    case "expired":
      return t("LOCK_EXPIRED", { host, which });
    case "invalid":
      return t("LOCK_INVALID", { host, which });
    default:
      return t("LOCK_UNKNOWN", { host });
  }
};

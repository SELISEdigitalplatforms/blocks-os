/**
 * The HTTPS certificates of a project's verified custom domains, as served by
 * `Domain/Certificates` and `Domain/RecheckCertificates` (spec #340 §6.6).
 */

export type CertificateState = "valid" | "expiring" | "expired" | "invalid" | "unknown";

export type CertificateProblem =
  | "name_mismatch"
  | "untrusted"
  | "not_yet_valid"
  | "timeout"
  | "refused"
  | "dns"
  | "not_public"
  | "handshake_failed";

export interface IDomainCertificate {
  host: string;
  state: CertificateState;
  problem: CertificateProblem | null;
  /** ISO date-time in UTC; null when the state is "unknown". */
  expiresAt: string | null;
  daysRemaining: number | null;
  issuer: string | null;
  /** The names the served certificate covers; only for "name_mismatch". */
  servedFor: string[] | null;
  /** When the check behind these facts ran, cached or not. */
  checkedAt: string;
}

export interface IDomainCertificateItem {
  /** Exactly as stored on the project, so it matches `IDomain.domain`. */
  domain: string;
  /** The worse of the two certificates' states. */
  state: CertificateState;
  domainCertificate: IDomainCertificate;
  apiCertificate: IDomainCertificate;
}

export interface IDomainCertificatesResponse {
  isSuccess: boolean;
  errors: Record<string, string> | null;
  /** A certificate with this many days or fewer left is "expiring". */
  warningDays: number;
  /** One item per checked domain, in the project's order. */
  domains: IDomainCertificateItem[];
}

export interface IRecheckCertificatesPayload {
  /** The domain as stored, or its bare host. */
  domain: string;
}

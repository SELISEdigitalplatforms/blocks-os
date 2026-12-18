import type { LinkedSecretStatus } from "@/cross-modules/secrets/models/secret.model";
import { tStatic } from "@seliseblocks/genesis-os";

const I18N_MODULE = "os.communication.mail";

export interface IEmailServiceData {
  id: string;
  name: string;
  configuration: string;
  subject: string;
  lastModified: Date;
  createdOn: Date;
  createdBy: string;
}

export interface IEmailLogs {
  itemId: string;
  timestamp: string;
  source: string;
  message: string;
  type: "divider" | "message" | "empty";
}

/**
 * `POST Mail/AssignTemplates`: the configuration, and either the chosen template ids or, with
 * `allMatching`, every template of its organization matching `searchKey` and `language`.
 */
export interface IAssignTemplatesRequest {
  configurationId: string;
  allMatching: boolean;
  templateIds?: string[];
  searchKey?: string;
  language?: string;
}

/** SPEC33 §6.1: copy a Default organization template to organizations, in the Worker. */
export interface ICopyTemplateToOrganizationsRequest {
  templateId: string;
  allOrganizations: boolean;
  organizationIds?: string[];
  existing: "keep" | "replace";
}

export interface ICopyTemplateToOrganizationsResponse {
  isSuccess: boolean;
  /** The queued job's id. */
  itemId?: string | null;
  errors?: unknown;
}

/** SPEC34 §6.1: delete a Default template now and its organizations' copies in the background. */
export interface IDeleteTemplateAcrossOrganizationsRequest {
  templateId: string;
  allOrganizations: boolean;
  /** Sent only when not all organizations; 1 to 1000. */
  organizationIds?: string[];
}

export interface IDeleteTemplateAcrossOrganizationsResponse {
  isSuccess: boolean;
  /** The queued job's id. */
  itemId?: string | null;
  errors?: unknown;
}

/** SPEC33 §6.2: an organization that already has its own template with the same name and language. */
export interface ITemplateOrganizationCopy {
  organizationId: string;
  templateId: string;
  lastUpdatedDate?: string;
}

export interface ITemplateOrganizationCopiesResponse {
  isSuccess: boolean;
  copies?: ITemplateOrganizationCopy[];
  errors?: unknown;
}

export interface IAssignTemplatesResponse {
  isSuccess: boolean;
  /** Templates that switched; ones already on the configuration don't count. */
  updatedCount?: number;
  errors?: Record<string, string> | null;
}

/** One page of the email template list (GetTemplates). Without an organization the server lists the Default organization's templates. */
export interface EmailTemplateListQuery {
  pageNumber: number;
  pageSize: number;
  searchKey: string;
  sortProperty?: string;
  isDescending?: boolean;
  language: string;
  mailConfigurationId: string;
  organizationId?: string;
}

export interface IEmailTemplate {
  itemId: string;
  createdDate?: string;
  lastUpdatedDate?: string;
  createdBy?: string;
  lastUpdatedBy?: string;
  /**
   * The organization the template belongs to; "default" for the Default organization. The API
   * always returns it; it is optional only because the console builds partial templates (a new
   * step-1 draft, a body-only save) that must not send one.
   */
  organizationId?: string;
  tags?: string[];
  mailConfigurationId?: string;
  templateBody?: string;
  jsonContent?: string;
  imageId?: string;
  imageUrl?: string;
  language?: string;
  name?: string;
  templateSubject?: string;
  generatedBy?: string;
}
export interface OpenStates {
  [key: string]: boolean;
}

export interface LogsEntryProps {
  logs: IEmailLogs[];
}

/**
 * Mail integration the tenant is configured to use. Mirrors the backend
 * `MailServiceProvider` enum, including its numeric values, which are
 * persisted and shared with blocks-logic and blocks-cli.
 */
export enum MailServiceProvider {
  /** Amazon Simple Email Service. */
  AmazonSes = 0,
  /** Zoho Mail transactional API. */
  Zoho = 1,
  /**
   * Exchange Online. Outbound through Microsoft Graph with OAuth client credentials,
   * or SMTP with a mailbox password; inbound through Microsoft Graph with OAuth client credentials only.
   */
  Office365Smtp = 2,
  /** Gmail / Google Workspace with an App Password, outbound and inbound. */
  Gmail = 3,
}

/** Mirrors the backend `MailAuthenticationType`. `Password` is the zero default. */
export enum MailAuthenticationType {
  Password = 0,
  OAuthClientCredentials = 1,
}

/** Mirrors the backend `MailSecurityMode`. `Legacy` means "defer to enableSSL". */
export enum MailSecurityMode {
  Legacy = 0,
  None = 1,
  StartTls = 2,
  SslOnConnect = 3,
}

/**
 * What the form and the details view need to know about a provider.
 *
 * An explicit entry per provider rather than anything derived from the enum.
 * `MailServiceProvider[value]` returns the TypeScript member name — it would
 * render "Office365Smtp" — so a reverse lookup is not a display contract. The
 * server stays authoritative; this drives presentation and early validation.
 */
export interface IMailTransport {
  host: string;
  port: number;
  securityMode: MailSecurityMode;
  enableSSL: boolean;
}

export interface IMailProviderCapability {
  value: MailServiceProvider;
  /** Exactly what the user sees, everywhere the provider is named. */
  label: string;
  supportsOutbound: boolean;
  supportsInbound: boolean;
  /**
   * The authentication methods offered per direction. The first entry is the
   * default; more than one means the form lets the user choose.
   */
  authentication: {
    outbound: readonly MailAuthenticationType[];
    inbound: readonly MailAuthenticationType[];
  };
  /**
   * Fixed transport per direction, for providers where it is a property of the
   * integration rather than a tenant choice. Present means the host and port
   * fields are read-only and prefilled from here.
   */
  transport?: {
    outbound?: IMailTransport;
    inbound?: IMailTransport;
  };
}

const PASSWORD_ONLY = [MailAuthenticationType.Password] as const;
const OAUTH_ONLY = [MailAuthenticationType.OAuthClientCredentials] as const;

export const MAIL_PROVIDERS: readonly IMailProviderCapability[] = [
  {
    value: MailServiceProvider.AmazonSes,
    label: "Amazon SES",
    supportsOutbound: true,
    supportsInbound: false,
    authentication: { outbound: PASSWORD_ONLY, inbound: PASSWORD_ONLY },
  },
  {
    value: MailServiceProvider.Zoho,
    label: "Zoho",
    supportsOutbound: true,
    supportsInbound: true,
    authentication: { outbound: PASSWORD_ONLY, inbound: PASSWORD_ONLY },
  },
  {
    value: MailServiceProvider.Office365Smtp,
    label: "Office 365",
    supportsOutbound: true,
    supportsInbound: true,
    authentication: {
      outbound: [MailAuthenticationType.OAuthClientCredentials, MailAuthenticationType.Password],
      // Inbound reads through Microsoft Graph, which takes no mailbox password.
      inbound: OAUTH_ONLY,
    },
    transport: {
      outbound: {
        host: "smtp.office365.com",
        port: 587,
        securityMode: MailSecurityMode.StartTls,
        enableSSL: false,
      },
      inbound: {
        host: "outlook.office365.com",
        port: 993,
        securityMode: MailSecurityMode.SslOnConnect,
        enableSSL: true,
      },
    },
  },
  {
    value: MailServiceProvider.Gmail,
    label: "Gmail",
    supportsOutbound: true,
    supportsInbound: true,
    authentication: { outbound: PASSWORD_ONLY, inbound: PASSWORD_ONLY },
    transport: {
      outbound: {
        host: "smtp.gmail.com",
        port: 587,
        securityMode: MailSecurityMode.StartTls,
        enableSSL: false,
      },
      inbound: {
        host: "imap.gmail.com",
        port: 993,
        securityMode: MailSecurityMode.SslOnConnect,
        enableSSL: true,
      },
    },
  },
] as const;

export const getMailAuthenticationLabel = (type: MailAuthenticationType): string =>
  type === MailAuthenticationType.OAuthClientCredentials
    ? tStatic(I18N_MODULE, "EMAIL_MODEL.AUTH_OAUTH_CLIENT_CREDENTIALS")
    : tStatic(I18N_MODULE, "EMAIL_MODEL.AUTH_USERNAME_PASSWORD");

export const getMailProvider = (
  provider: MailServiceProvider,
): IMailProviderCapability | undefined => MAIL_PROVIDERS.find((p) => p.value === provider);

export const getAuthenticationOptions = (
  provider: MailServiceProvider,
  isInbound: boolean,
): readonly MailAuthenticationType[] => {
  const capability = getMailProvider(provider);
  if (!capability) {
    return PASSWORD_ONLY;
  }
  return isInbound ? capability.authentication.inbound : capability.authentication.outbound;
};

export const getFixedTransport = (
  provider: MailServiceProvider,
  isInbound: boolean,
): IMailTransport | undefined => {
  const transport = getMailProvider(provider)?.transport;
  return isInbound ? transport?.inbound : transport?.outbound;
};

/**
 * The provider's display name, or the raw numeric value for one this client
 * does not know about — a server that has shipped a provider ahead of the UI
 * should not render a blank.
 */
export const getMailProviderLabel = (provider: MailServiceProvider): string =>
  getMailProvider(provider)?.label ??
  tStatic(I18N_MODULE, "EMAIL_MODEL.UNKNOWN_PROVIDER", { provider });

export const getMailProvidersFor = (isInbound: boolean): IMailProviderCapability[] =>
  MAIL_PROVIDERS.filter((p) => (isInbound ? p.supportsInbound : p.supportsOutbound));

/**
 * Whether a configuration authenticates with a username and password. The
 * record's own authentication type wins; without one, the provider's default
 * for the direction decides.
 */
export const usesPasswordAuthentication = (
  provider: MailServiceProvider,
  isInbound = false,
  authenticationType?: MailAuthenticationType,
): boolean =>
  (authenticationType ?? getAuthenticationOptions(provider, isInbound)[0]) ===
  MailAuthenticationType.Password;

export interface IEmailConfig {
  configurationId: string;
  configurationName: string;
  host: string;
  port: number;
  enableSSL: boolean;
  senderName: string;
  senderAddress: string;
  senderUserName: string;
  accountPassword: string;
  itemId: string;
  name: string;
  isDefault: boolean;
  isInbound: boolean;
  /**
   * The project's copy of the platform default: mail goes out with the Blocks platform's own server
   * and credentials, so this record holds no host, port or credential to show.
   */
  isPlatformManaged?: boolean;
  provider: MailServiceProvider;

  authenticationType?: MailAuthenticationType;
  securityMode?: MailSecurityMode;
  /** The Microsoft Entra tenant id, not the Blocks tenant id. */
  tenantId?: string;
  clientId?: string;
  mailboxAddress?: string;
  /**
   * Write-only. Sent on save, never returned by the API; blank on edit means
   * "keep the secret on file".
   */
  clientSecret?: string;
  /**
   * Whether a usable secret is on file. The read-side stand-in for the value. False when the
   * linked secret was archived or no longer exists; true while its status is unavailable.
   */
  isClientSecretConfigured?: boolean;
  /**
   * The linked client secret's state, computed by the server on every read. Present only for
   * Office 365 OAuth configurations.
   */
  clientSecretStatus?: LinkedSecretStatus;
  /** The organization the configuration belongs to; `"default"` for the Default organization. */
  organizationId?: string;
  /** Whether it is its organization's default. */
  isOrganizationDefault?: boolean;
  /**
   * Whether it is the project default: the Default organization configuration that every
   * organization without a default of its own sends through, before the platform default.
   */
  isProjectFallback?: boolean;
  /**
   * The organizations this Default organization configuration is the shared default of: each uses
   * it while it has no default of its own. Enabled organizations only; on an organization's page
   * the server trims it to that organization (or nothing).
   */
  defaultForOrganizationIds?: string[];
}

/**
 * Lifecycle status of a single email message as reported by the underlying
 * provider or recorded by the platform's mail pipeline.
 */
export enum MailStatus {
  /** Message was accepted by the sending provider. */
  Sent = "Sent",
  /** Recipient's mail server accepted the message. */
  Delivered = "Delivered",
  /** Recipient's mail server permanently rejected the message. */
  Bounced = "Bounced",
  /** Recipient marked the message as spam / abuse. */
  Complained = "Complained",
  /** Sending provider rejected the message before delivery (policy or content). */
  Rejected = "Rejected",
  /** Message was received from an external mailbox (inbound mail). */
  Received = "Received",
  /** The send attempt failed before the provider accepted the message; see `failureCode`. */
  Failed = "Failed",
}

export interface IEmailUsage {
  /** Id of one stored status row; the details route uses it (a Message-ID ends in a dotted domain). */
  itemId: string;
  messageId: string;
  subject: string;
  from: string;
  to: string;
  body: string;
  status: string;
  error: string;
  date: string;
  /**
   * No longer read by the client: the details read returns `null` and the stored message is
   * fetched on demand from `GetMailBoxMailSource` (see `IMailBoxMailContent.rawMimeLength`).
   */
  rawMime?: string | null;
  isInbound?: boolean;
  /** The inbound configuration that read the mail. Empty for outbound mail. */
  mailServerConfigurationId?: string | null;
  /** Parsed from the stored MIME on the details read. Absent for outbound mail. */
  content?: IMailBoxMailContent | null;
  /** Id of the send attempt (the id in "Mail id: <id>" of the send response). Absent on older and inbound mail. */
  mailId?: string | null;
  /** Template purpose of the send attempt. */
  purpose?: string | null;
  /** Provider that handled the send attempt, for example `AmazonSes`. */
  provider?: string | null;
  /** Safe, constant code of a failed send attempt, for example `SMTP_CONNECT_FAILED`. */
  failureCode?: string | null;
}

export interface IMailBoxMailAttachment {
  fileName: string;
  contentType: string;
  size?: number | null;
}

export interface IMailBoxMailContent {
  htmlBody?: string | null;
  textBody?: string | null;
  cc?: string | null;
  replyTo?: string | null;
  attachments: IMailBoxMailAttachment[];
  /** Length of the stored message source; above 0 the `.eml` and the Original view are offered. */
  rawMimeLength?: number;
  /** The message is too large to parse: no bodies or attachments, only the `.eml`. */
  previewTooLarge?: boolean;
}

export interface IEmailUsageResponse {
  totalCount: number;
  mails: IEmailUsage[];
  errors: Record<string, unknown> | null;
  isSuccess: boolean;
}

export interface IGetMailBoxMailResponse {
  mail: IEmailUsage;
  content?: IMailBoxMailContent | null;
  errors: Record<string, unknown> | null;
  isSuccess: boolean;
}

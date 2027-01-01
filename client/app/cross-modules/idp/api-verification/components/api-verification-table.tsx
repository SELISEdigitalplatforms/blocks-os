import { useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Switch } from "@/components/ui-kits/switch/switch";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { API_VERIFICATION_I18N_MODULE } from "../constants/api-verification.constant";
import type { ApiVerificationField, IApiVerificationItem } from "../models/api-verification.model";
import {
  CHECK_FIELDS,
  OPTION_FIELDS,
  isCheckLeftOver,
  serviceLabel,
  showsCheck,
  showsOptions,
  switchBlock,
  type ApiVerificationAvailability,
  type ApiVerificationPermissions,
  type SwitchBlock,
} from "../utils/api-verification-rows";

/** Ids of the texts the switches are described by (the descriptions below the table, the reasons above it). */
export const DESCRIPTION_IDS: Record<ApiVerificationField, string> = {
  requireCaptcha: "api-verification-description-captcha",
  requireMfa: "api-verification-description-mfa",
  allowUserless: "api-verification-description-userless",
  allowBackground: "api-verification-description-background",
};
export const NOTICE_ID = "api-verification-notice";
export const MFA_NOTE_ID = "api-verification-mfa-note";
export const REASON_IDS: Record<
  Exclude<SwitchBlock, null | "only-off" | "not-configured">,
  string
> = {
  "view-only": "api-verification-reason-view-only",
  "needs-delete": "api-verification-reason-needs-delete",
  "delete-only": "api-verification-reason-delete-only",
};
export const NOT_CONFIGURED_IDS = {
  requireCaptcha: "api-verification-reason-captcha",
  requireMfa: "api-verification-reason-mfa",
} as const;

/** The id of the line above the table that says why a switch is blocked, if there is one. */
const reasonIdOf = (block: SwitchBlock, field: ApiVerificationField): string | undefined => {
  if (block === null || block === "only-off") return undefined;
  if (block !== "not-configured") return REASON_IDS[block];
  return field === "requireCaptcha" || field === "requireMfa"
    ? NOT_CONFIGURED_IDS[field]
    : undefined;
};

const COLUMN_KEYS: Record<ApiVerificationField, string> = {
  requireCaptcha: "API_VERIFICATION.COLUMN_CAPTCHA",
  requireMfa: "API_VERIFICATION.COLUMN_MFA",
  allowUserless: "API_VERIFICATION.COLUMN_USERLESS",
  allowBackground: "API_VERIFICATION.COLUMN_BACKGROUND",
};

const FIELDS: ApiVerificationField[] = [...CHECK_FIELDS, ...OPTION_FIELDS];

interface ApiVerificationTableProps {
  apis: IApiVerificationItem[];
  permissions: ApiVerificationPermissions;
  availability: ApiVerificationAvailability;
  /** API names whose change is being saved: their controls wait for the answer. */
  busy: ReadonlySet<string>;
  onChange: (api: IApiVerificationItem, field: ApiVerificationField, on: boolean) => void;
}

const rowNoteId = (api: IApiVerificationItem) => `api-verification-note-${api.apiName}`;

export function ApiVerificationTable({
  apis,
  permissions,
  availability,
  busy,
  onChange,
}: Readonly<ApiVerificationTableProps>) {
  const { t } = useT(API_VERIFICATION_I18N_MODULE);

  return (
    <div className="overflow-x-auto rounded-sm border border-border bg-card">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead className="min-w-56">{t("API_VERIFICATION.COLUMN_API")}</TableHead>
            {FIELDS.map((field) => (
              <TableHead key={field} className="w-32 text-center">
                {t(COLUMN_KEYS[field])}
              </TableHead>
            ))}
          </TableRow>
        </TableHeader>
        <TableBody>
          {apis.map((api) => (
            <ApiRow
              key={api.apiName}
              api={api}
              permissions={permissions}
              availability={availability}
              busy={busy.has(api.apiName)}
              onChange={onChange}
            />
          ))}
        </TableBody>
      </Table>
    </div>
  );
}

interface ApiRowProps {
  api: IApiVerificationItem;
  permissions: ApiVerificationPermissions;
  availability: ApiVerificationAvailability;
  busy: boolean;
  onChange: ApiVerificationTableProps["onChange"];
}

function ApiRow({ api, permissions, availability, busy, onChange }: Readonly<ApiRowProps>) {
  const { t } = useT(API_VERIFICATION_I18N_MODULE);
  const leftOver = CHECK_FIELDS.some((field) => isCheckLeftOver(api, field));
  const note = api.inCatalog
    ? leftOver && t("API_VERIFICATION.CHECK_NO_LONGER_OFFERED")
    : t("API_VERIFICATION.NOT_IN_LIST");

  const shows = (field: ApiVerificationField) =>
    field === "requireCaptcha" || field === "requireMfa"
      ? showsCheck(api, field)
      : showsOptions(api);

  return (
    <TableRow>
      <TableCell>
        <div className="flex flex-wrap items-center gap-2">
          <span className="break-all text-sm font-medium text-high-emphasis">{api.apiName}</span>
          {api.isPublic && <Badge variant="outline">{t("API_VERIFICATION.PUBLIC")}</Badge>}
        </div>
        <div className="text-xs text-muted-foreground">{serviceLabel(api.service)}</div>
        {note && (
          <p id={rowNoteId(api)} className="mt-1 text-xs text-medium-emphasis">
            {note}
          </p>
        )}
      </TableCell>
      {FIELDS.map((field) => (
        <TableCell key={field} className="text-center">
          {shows(field) ? (
            <RuleSwitch
              api={api}
              field={field}
              block={switchBlock(api, field, permissions, availability)}
              busy={busy}
              noteId={note ? rowNoteId(api) : undefined}
              onChange={onChange}
            />
          ) : (
            <span className="sr-only">{t("API_VERIFICATION.NOT_AVAILABLE")}</span>
          )}
        </TableCell>
      ))}
    </TableRow>
  );
}

interface RuleSwitchProps {
  api: IApiVerificationItem;
  field: ApiVerificationField;
  block: SwitchBlock;
  busy: boolean;
  noteId?: string;
  onChange: ApiVerificationTableProps["onChange"];
}

/**
 * One switch. While its row saves it stays focusable (`aria-disabled`, clicks ignored), so focus
 * stays on it after the answer; a blocked switch is disabled, with its reason as description.
 */
function RuleSwitch({ api, field, block, busy, noteId, onChange }: Readonly<RuleSwitchProps>) {
  const { t } = useT(API_VERIFICATION_I18N_MODULE);
  const reasonId = reasonIdOf(block, field);
  const describedBy = [
    DESCRIPTION_IDS[field],
    field === "requireMfa" ? MFA_NOTE_ID : undefined,
    reasonId,
    noteId,
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <span className="inline-flex justify-center">
      <Switch
        checked={api[field]}
        disabled={block !== null}
        aria-disabled={busy || undefined}
        aria-label={t("API_VERIFICATION.SWITCH_LABEL", {
          api: api.apiName,
          column: t(COLUMN_KEYS[field]),
        })}
        aria-describedby={describedBy}
        onCheckedChange={(on) => {
          if (!busy) onChange(api, field, on);
        }}
      />
    </span>
  );
}

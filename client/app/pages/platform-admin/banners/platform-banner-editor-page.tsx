import { useEffect, useRef, useState } from "react";
import type { ReactNode, RefObject } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import type { TFunction } from "@seliseblocks/genesis-os/i18n";
import { Loader2 } from "lucide-react";
import { PageHeader } from "@/components/page-header/page-header";
import { PlatformBannerDetails } from "@/components/platform-banner/platform-banner-details";
import { PlatformBannerStrip } from "@/components/platform-banner/platform-banner-strip";
import { PLATFORM_BANNER_APPS } from "@/components/platform-banner/platform-banner-apps";
import {
  PLATFORM_BANNER_TYPES,
  type PlatformBannerType,
} from "@/components/platform-banner/platform-banner.types";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { showSuccessToast } from "@/hooks/use-toast";
import { formatUiNumber } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import { BannerMarkdownToolbar } from "@/pages/platform-admin/banners/banner-markdown-toolbar";
import { PlatformBannerMarkdown } from "@/components/platform-banner/platform-banner-markdown";
import {
  BANNER_LIMITS,
  STATUS_BADGES,
  STATUS_LABELS,
  TYPE_LABELS,
  bannerStatusAt,
  formatBannerDate,
  httpStatusOf,
  parseLocalInputValue,
  toLocalInputValue,
  toUtcIso,
} from "@/pages/platform-admin/banners/banner-status";
import {
  usePlatformBanner,
  useSavePlatformBanner,
} from "@/pages/platform-admin/banners/use-platform-banners";
import type {
  IPlatformBannerDetail,
  ISavePlatformBannerRequest,
  PlatformBannerStatus,
} from "@/pages/platform-admin/platform-admin.service";

const I18N_MODULE = "os.platform-admin";

/** The editor's values. Dates are `datetime-local` strings in the browser's time zone. */
export interface IBannerForm {
  name: string;
  message: string;
  type: PlatformBannerType;
  isClosable: boolean;
  /** Whole hours as typed; empty: a closed banner stays closed until it is edited. */
  reopenAfterHours: string;
  /** The ticked apps; all six ticked is "All apps" (which also covers apps added later). */
  apps: string[];
  startMode: "now" | "at";
  start: string;
  endMode: "never" | "at";
  end: string;
  hasDetails: boolean;
  linkText: string;
  title: string;
  content: string;
  autoOpen: boolean;
  isEnabled: boolean;
}

const ALL_APP_IDS: string[] = PLATFORM_BANNER_APPS.map((app) => app.id);

/** New banner defaults (§4): Info, closable (shown again after 24 hours), all apps, from now, no end, no details, not shown. */
export const emptyBannerForm = (linkText: string): IBannerForm => ({
  name: "",
  message: "",
  type: "Info",
  isClosable: true,
  reopenAfterHours: "24",
  apps: [...ALL_APP_IDS],
  startMode: "now",
  start: "",
  endMode: "never",
  end: "",
  hasDetails: false,
  linkText,
  title: "",
  content: "",
  autoOpen: false,
  isEnabled: false,
});

export const formFromBanner = (banner: IPlatformBannerDetail, linkText: string): IBannerForm => ({
  name: banner.name,
  message: banner.message,
  type: banner.type,
  isClosable: banner.isClosable,
  reopenAfterHours: banner.reopenAfterHours ? String(banner.reopenAfterHours) : "",
  apps: banner.allApps ? [...ALL_APP_IDS] : ALL_APP_IDS.filter((id) => banner.apps.includes(id)),
  startMode: banner.startsAt ? "at" : "now",
  start: banner.startsAt ? toLocalInputValue(banner.startsAt) : "",
  endMode: banner.endsAt ? "at" : "never",
  end: banner.endsAt ? toLocalInputValue(banner.endsAt) : "",
  hasDetails: Boolean(banner.details),
  linkText: banner.details ? banner.details.linkText : linkText,
  title: banner.details?.title ?? "",
  content: banner.details?.content ?? "",
  autoOpen: banner.details?.autoOpen ?? false,
  isEnabled: banner.isEnabled,
});

/** The typed hours: null when empty, NaN when not a whole number from 1 to 720. */
const reopenHoursOf = (form: IBannerForm): number | null => {
  const text = form.reopenAfterHours.trim();
  if (!text) return null;
  const hours = /^\d+$/.test(text) ? Number(text) : Number.NaN;
  return hours >= 1 && hours <= BANNER_LIMITS.reopenAfterHours ? hours : Number.NaN;
};

const isAllApps = (form: IBannerForm) => ALL_APP_IDS.every((id) => form.apps.includes(id));

const startOf = (form: IBannerForm) =>
  form.startMode === "at" ? parseLocalInputValue(form.start) : null;

const endOf = (form: IBannerForm) =>
  form.endMode === "at" ? parseLocalInputValue(form.end) : null;

/** The request body: trimmed texts, UTC dates, `details: null` when the window is off. */
export const toSaveRequest = (
  form: IBannerForm,
  id: string | null,
  version: number | null,
): ISavePlatformBannerRequest => {
  const allApps = isAllApps(form);
  const start = startOf(form);
  const end = endOf(form);
  return {
    id,
    version,
    name: form.name.trim(),
    message: form.message.trim(),
    type: form.type,
    isClosable: form.isClosable,
    reopenAfterHours: form.isClosable ? reopenHoursOf(form) : null,
    allApps,
    apps: allApps ? [] : form.apps,
    startsAt: start ? toUtcIso(start) : null,
    endsAt: end ? toUtcIso(end) : null,
    isEnabled: form.isEnabled,
    details: form.hasDetails
      ? {
          linkText: form.linkText.trim(),
          title: form.title.trim(),
          content: form.content,
          autoOpen: form.autoOpen,
        }
      : null,
  };
};

export type BannerField =
  | "name"
  | "message"
  | "reopenAfterHours"
  | "apps"
  | "start"
  | "end"
  | "linkText"
  | "title"
  | "content";

/** Field errors as `os.platform-admin` keys, in form order. */
export type BannerFieldErrors = Partial<Record<BannerField, string>>;

const FIELD_ORDER: BannerField[] = [
  "name",
  "message",
  "reopenAfterHours",
  "apps",
  "start",
  "end",
  "linkText",
  "title",
  "content",
];

/** A required text: its "required" key when blank, its "too long" key past the limit, else nothing. */
const textError = (value: string, max: number, requiredKey: string, tooLongKey: string) => {
  const trimmed = value.trim();
  if (!trimmed) return requiredKey;
  return trimmed.length > max ? tooLongKey : undefined;
};

const dateErrors = (form: IBannerForm): BannerFieldErrors => {
  const errors: BannerFieldErrors = {};
  const start = startOf(form);
  const end = endOf(form);
  if (form.startMode === "at" && !start)
    errors.start = "PLATFORM_ADMIN.BANNER_ERROR_START_REQUIRED";
  if (form.endMode === "at" && !end) errors.end = "PLATFORM_ADMIN.BANNER_ERROR_END_REQUIRED";
  else if (start && end && end.getTime() <= start.getTime())
    errors.end = "PLATFORM_ADMIN.BANNER_ERROR_END_BEFORE_START";
  return errors;
};

const detailsErrors = (form: IBannerForm): BannerFieldErrors => {
  if (!form.hasDetails) return {};
  const errors: BannerFieldErrors = {
    title: textError(
      form.title,
      BANNER_LIMITS.title,
      "PLATFORM_ADMIN.BANNER_ERROR_TITLE_REQUIRED",
      "PLATFORM_ADMIN.BANNER_ERROR_TITLE_TOO_LONG",
    ),
  };
  if (form.linkText.trim().length > BANNER_LIMITS.linkText)
    errors.linkText = "PLATFORM_ADMIN.BANNER_ERROR_LINK_TEXT_TOO_LONG";
  if (form.content.length > BANNER_LIMITS.content)
    errors.content = "PLATFORM_ADMIN.BANNER_ERROR_CONTENT_TOO_LONG";
  return errors;
};

/** The §6.2 rules the editor can check before sending (the server checks them again). */
export const validateBannerForm = (form: IBannerForm): BannerFieldErrors => {
  const errors: BannerFieldErrors = {
    name: textError(
      form.name,
      BANNER_LIMITS.name,
      "PLATFORM_ADMIN.BANNER_ERROR_NAME_REQUIRED",
      "PLATFORM_ADMIN.BANNER_ERROR_NAME_TOO_LONG",
    ),
    message: textError(
      form.message,
      BANNER_LIMITS.message,
      "PLATFORM_ADMIN.BANNER_ERROR_MESSAGE_REQUIRED",
      "PLATFORM_ADMIN.BANNER_ERROR_MESSAGE_TOO_LONG",
    ),
    reopenAfterHours:
      form.isClosable && Number.isNaN(reopenHoursOf(form))
        ? "PLATFORM_ADMIN.BANNER_ERROR_REOPEN_AFTER"
        : undefined,
    apps: form.apps.length === 0 ? "PLATFORM_ADMIN.BANNER_ERROR_APPS_REQUIRED" : undefined,
    ...dateErrors(form),
    ...detailsErrors(form),
  };
  // Only the fields with a problem: the editor counts the keys to decide whether to send.
  return Object.fromEntries(
    Object.entries(errors).filter(([, key]) => key !== undefined),
  ) as BannerFieldErrors;
};

/** The server's 400 error keys (§6.6) as the editor's own field messages. */
export const fieldErrorsFromServer = (
  serverErrors: Record<string, unknown> | undefined,
  form: IBannerForm,
): BannerFieldErrors => {
  const local = validateBannerForm(form);
  const errors: BannerFieldErrors = {};
  const has = (key: string) => Boolean(serverErrors && key in serverErrors);
  if (has("Name")) errors.name = local.name ?? "PLATFORM_ADMIN.BANNER_ERROR_NAME_TOO_LONG";
  if (has("Message"))
    errors.message = local.message ?? "PLATFORM_ADMIN.BANNER_ERROR_MESSAGE_REQUIRED";
  if (has("ReopenAfterHours")) errors.reopenAfterHours = "PLATFORM_ADMIN.BANNER_ERROR_REOPEN_AFTER";
  if (has("Apps")) errors.apps = "PLATFORM_ADMIN.BANNER_ERROR_APPS_REQUIRED";
  if (has("EndsAt")) errors.end = "PLATFORM_ADMIN.BANNER_ERROR_END_BEFORE_START";
  if (has("Details.LinkText")) errors.linkText = "PLATFORM_ADMIN.BANNER_ERROR_LINK_TEXT_TOO_LONG";
  if (has("Details.Title"))
    errors.title = local.title ?? "PLATFORM_ADMIN.BANNER_ERROR_TITLE_TOO_LONG";
  if (has("Details.Content")) errors.content = "PLATFORM_ADMIN.BANNER_ERROR_CONTENT_TOO_LONG";
  return errors;
};

/** What a failed Save shows next to the buttons, besides field errors. */
type SaveProblem = "fields" | "cap" | "conflict" | "gone" | "failed";

const FIELD_IDS: Record<BannerField, string> = {
  name: "banner-name",
  message: "banner-message",
  reopenAfterHours: "banner-reopen-after",
  apps: "banner-apps",
  start: "banner-start",
  end: "banner-end",
  linkText: "banner-link-text",
  title: "banner-title",
  content: "banner-content",
};

const errorId = (field: BannerField) => `${FIELD_IDS[field]}-error`;

function FieldError({
  field,
  errors,
  t,
}: Readonly<{ field: BannerField; errors: BannerFieldErrors; t: TFunction }>) {
  const key = errors[field];
  if (!key) return null;
  return (
    <p id={errorId(field)} className="mt-1.5 text-sm text-destructive">
      {t(key)}
    </p>
  );
}

/** `aria-invalid` and `aria-describedby` for a field with an error. */
const invalidProps = (field: BannerField, errors: BannerFieldErrors, hintId?: string) => {
  const describedBy = [hintId, errors[field] ? errorId(field) : undefined]
    .filter(Boolean)
    .join(" ");
  return {
    "aria-invalid": errors[field] ? true : undefined,
    "aria-describedby": describedBy || undefined,
  };
};

function Section({
  id,
  title,
  hint,
  children,
  action,
}: Readonly<{
  id: string;
  title: ReactNode;
  hint?: string;
  children?: ReactNode;
  action?: ReactNode;
}>) {
  return (
    <Card>
      <CardContent className="space-y-4 p-5">
        <div className="flex items-start justify-between gap-4">
          <div>
            <h2 id={id} className="text-base font-semibold">
              {title}
            </h2>
            {hint && <p className="mt-1 text-xs text-muted-foreground">{hint}</p>}
          </div>
          {action}
        </div>
        {children}
      </CardContent>
    </Card>
  );
}

function SwitchRow({
  id,
  label,
  hint,
  checked,
  onChange,
}: Readonly<{
  id: string;
  label: string;
  hint: string;
  checked: boolean;
  onChange: (value: boolean) => void;
}>) {
  return (
    <div className="flex items-start justify-between gap-4">
      <div>
        <p id={id} className="text-sm font-semibold">
          {label}
        </p>
        <p id={`${id}-hint`} className="mt-0.5 text-xs text-muted-foreground">
          {hint}
        </p>
      </div>
      <Switch
        checked={checked}
        onCheckedChange={onChange}
        aria-labelledby={id}
        aria-describedby={`${id}-hint`}
      />
    </div>
  );
}

function Counter({ count, max, t }: Readonly<{ count: number; max: number; t: TFunction }>) {
  return (
    <span
      className={cn(
        "whitespace-nowrap text-xs",
        count > max ? "text-destructive" : "text-muted-foreground",
      )}
    >
      {t("PLATFORM_ADMIN.BANNER_COUNTER", {
        count: formatUiNumber(count),
        max: formatUiNumber(max),
      })}
    </span>
  );
}

interface ISectionProps {
  form: IBannerForm;
  update: (patch: Partial<IBannerForm>) => void;
  errors: BannerFieldErrors;
  t: TFunction;
}

const TYPE_HINTS: Record<PlatformBannerType, string> = {
  Info: "PLATFORM_ADMIN.BANNER_TYPE_INFO_HINT",
  Warning: "PLATFORM_ADMIN.BANNER_TYPE_WARNING_HINT",
  Critical: "PLATFORM_ADMIN.BANNER_TYPE_CRITICAL_HINT",
  Success: "PLATFORM_ADMIN.BANNER_TYPE_SUCCESS_HINT",
};

function BannerSection({ form, update, errors, t }: Readonly<ISectionProps>) {
  return (
    <Section id="banner-section" title={t("PLATFORM_ADMIN.BANNER_COLUMN_BANNER")}>
      <div>
        <Label htmlFor={FIELD_IDS.name} className="text-sm font-semibold">
          {t("PLATFORM_ADMIN.NAME")}
        </Label>
        <Input
          id={FIELD_IDS.name}
          className={cn("mt-2", errors.name && "border-destructive")}
          value={form.name}
          maxLength={BANNER_LIMITS.name}
          placeholder={t("PLATFORM_ADMIN.BANNER_NAME_PLACEHOLDER")}
          onChange={(event) => update({ name: event.target.value })}
          {...invalidProps("name", errors, "banner-name-hint")}
        />
        <p id="banner-name-hint" className="mt-1.5 text-xs text-muted-foreground">
          {t("PLATFORM_ADMIN.BANNER_NAME_HINT")}
        </p>
        <FieldError field="name" errors={errors} t={t} />
      </div>

      <div>
        <Label htmlFor={FIELD_IDS.message} className="text-sm font-semibold">
          {t("PLATFORM_ADMIN.BANNER_MESSAGE")}
        </Label>
        <Textarea
          id={FIELD_IDS.message}
          rows={3}
          className={cn("mt-2 resize-y", errors.message && "border-destructive")}
          value={form.message}
          placeholder={t("PLATFORM_ADMIN.BANNER_MESSAGE_PLACEHOLDER")}
          // One line: Enter adds nothing, and pasted line breaks become spaces.
          onKeyDown={(event) => {
            if (event.key === "Enter") event.preventDefault();
          }}
          onChange={(event) =>
            update({ message: event.target.value.replace(/[\r\n\u0085\u2028\u2029]+/g, " ") })
          }
          {...invalidProps("message", errors, "banner-message-hint")}
        />
        <div className="mt-1.5 flex justify-between gap-3">
          <p id="banner-message-hint" className="text-xs text-muted-foreground">
            {t("PLATFORM_ADMIN.BANNER_MESSAGE_HINT")}
          </p>
          <Counter count={form.message.trim().length} max={BANNER_LIMITS.message} t={t} />
        </div>
        <FieldError field="message" errors={errors} t={t} />
      </div>

      <fieldset>
        <legend className="mb-2 text-sm font-semibold">
          {t("PLATFORM_ADMIN.BANNER_COLUMN_TYPE")}
        </legend>
        <RadioGroup
          value={form.type}
          onValueChange={(value) => update({ type: value as PlatformBannerType })}
          className="grid grid-cols-1 gap-2.5 sm:grid-cols-2"
        >
          {PLATFORM_BANNER_TYPES.map((type) => (
            <Label
              key={type}
              htmlFor={`banner-type-${type}`}
              className={cn(
                "flex cursor-pointer items-start gap-2.5 rounded-lg border-2 p-3",
                form.type === type ? "border-primary" : "border-border",
              )}
            >
              <RadioGroupItem id={`banner-type-${type}`} value={type} className="mt-0.5" />
              <span>
                <span className="block text-sm font-semibold">{t(TYPE_LABELS[type])}</span>
                <span className="mt-0.5 block text-xs font-normal text-muted-foreground">
                  {t(TYPE_HINTS[type])}
                </span>
              </span>
            </Label>
          ))}
        </RadioGroup>
      </fieldset>

      <SwitchRow
        id="banner-closable"
        label={t("PLATFORM_ADMIN.BANNER_USERS_CAN_CLOSE")}
        hint={t("PLATFORM_ADMIN.BANNER_USERS_CAN_CLOSE_HINT")}
        checked={form.isClosable}
        onChange={(isClosable) => update({ isClosable })}
      />
      {form.isClosable && (
        <div>
          <Label htmlFor={FIELD_IDS.reopenAfterHours} className="text-sm font-semibold">
            {t("PLATFORM_ADMIN.BANNER_REOPEN_AFTER")}
          </Label>
          <Input
            id={FIELD_IDS.reopenAfterHours}
            // Not type="number": it reports text it cannot read as empty, which here means "stay closed".
            inputMode="numeric"
            autoComplete="off"
            className={cn("mt-2 w-32", errors.reopenAfterHours && "border-destructive")}
            value={form.reopenAfterHours}
            onChange={(event) => update({ reopenAfterHours: event.target.value })}
            {...invalidProps("reopenAfterHours", errors, "banner-reopen-after-hint")}
          />
          <p id="banner-reopen-after-hint" className="mt-1.5 text-xs text-muted-foreground">
            {t("PLATFORM_ADMIN.BANNER_REOPEN_AFTER_HINT")}
          </p>
          <FieldError field="reopenAfterHours" errors={errors} t={t} />
        </div>
      )}
    </Section>
  );
}

function WhereSection({ form, update, errors, t }: Readonly<ISectionProps>) {
  const allApps = isAllApps(form);
  const toggleApp = (id: string, checked: boolean) =>
    update({
      apps: checked
        ? ALL_APP_IDS.filter((app) => app === id || form.apps.includes(app))
        : form.apps.filter((app) => app !== id),
    });
  return (
    <Section
      id="banner-where"
      title={t("PLATFORM_ADMIN.BANNER_WHERE_IT_SHOWS")}
      hint={t("PLATFORM_ADMIN.BANNER_WHERE_IT_SHOWS_HINT")}
    >
      <fieldset id={FIELD_IDS.apps} tabIndex={-1} {...invalidProps("apps", errors)}>
        <legend className="sr-only">{t("PLATFORM_ADMIN.BANNER_COLUMN_APPS")}</legend>
        <Label className="flex min-h-8 cursor-pointer items-center gap-2 text-sm font-semibold">
          <Checkbox
            checked={allApps}
            onCheckedChange={(checked) =>
              update({ apps: checked === true ? [...ALL_APP_IDS] : [] })
            }
          />
          {t("PLATFORM_ADMIN.BANNER_ALL_APPS")}
        </Label>
        <div className="mt-2 flex flex-wrap gap-2">
          {PLATFORM_BANNER_APPS.map((app) => (
            <Label
              key={app.id}
              className="flex h-10 cursor-pointer items-center gap-2 rounded-md border px-3 text-sm font-normal"
            >
              <Checkbox
                checked={form.apps.includes(app.id)}
                onCheckedChange={(checked) => toggleApp(app.id, checked === true)}
              />
              {t(app.labelKey)}
            </Label>
          ))}
        </div>
      </fieldset>
      <FieldError field="apps" errors={errors} t={t} />
    </Section>
  );
}

/** A local date-time an hour from now, rounded to the minute: the first value of a newly picked date. */
const soon = (hours: number) => {
  const date = new Date(Date.now() + hours * 60 * 60 * 1000);
  date.setSeconds(0, 0);
  return toLocalInputValue(date);
};

function WhenSection({ form, update, errors, t }: Readonly<ISectionProps>) {
  return (
    <Section
      id="banner-when"
      title={t("PLATFORM_ADMIN.BANNER_WHEN_IT_SHOWS")}
      hint={t("PLATFORM_ADMIN.BANNER_WHEN_IT_SHOWS_HINT")}
    >
      <fieldset>
        <legend className="mb-1.5 text-sm font-semibold">{t("PLATFORM_ADMIN.BANNER_START")}</legend>
        <RadioGroup
          value={form.startMode}
          onValueChange={(value) =>
            update(
              value === "at"
                ? { startMode: "at", start: form.start || soon(0) }
                : { startMode: "now" },
            )
          }
          className="gap-1"
        >
          <Label className="flex min-h-8 cursor-pointer items-center gap-2 text-sm font-normal">
            <RadioGroupItem value="now" />
            {t("PLATFORM_ADMIN.BANNER_START_NOW")}
          </Label>
          <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
            <Label className="flex min-h-8 cursor-pointer items-center gap-2 text-sm font-normal">
              <RadioGroupItem value="at" />
              {t("PLATFORM_ADMIN.BANNER_FROM")}
            </Label>
            <Input
              id={FIELD_IDS.start}
              type="datetime-local"
              className={cn("w-auto", errors.start && "border-destructive")}
              aria-label={t("PLATFORM_ADMIN.BANNER_START_DATE_TIME")}
              value={form.start}
              disabled={form.startMode !== "at"}
              onChange={(event) => update({ start: event.target.value, startMode: "at" })}
              {...invalidProps("start", errors)}
            />
          </div>
        </RadioGroup>
        <FieldError field="start" errors={errors} t={t} />
      </fieldset>

      <fieldset>
        <legend className="mb-1.5 text-sm font-semibold">{t("PLATFORM_ADMIN.BANNER_END")}</legend>
        <RadioGroup
          value={form.endMode}
          onValueChange={(value) =>
            update(
              value === "at"
                ? { endMode: "at", end: form.end || soon(24 * 7) }
                : { endMode: "never" },
            )
          }
          className="gap-1"
        >
          <Label className="flex min-h-8 cursor-pointer items-center gap-2 text-sm font-normal">
            <RadioGroupItem value="never" />
            {t("PLATFORM_ADMIN.BANNER_END_NEVER")}
          </Label>
          <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
            <Label className="flex min-h-8 cursor-pointer items-center gap-2 text-sm font-normal">
              <RadioGroupItem value="at" />
              {t("PLATFORM_ADMIN.BANNER_UNTIL")}
            </Label>
            <Input
              id={FIELD_IDS.end}
              type="datetime-local"
              className={cn("w-auto", errors.end && "border-destructive")}
              aria-label={t("PLATFORM_ADMIN.BANNER_END_DATE_TIME")}
              value={form.end}
              disabled={form.endMode !== "at"}
              onChange={(event) => update({ end: event.target.value, endMode: "at" })}
              {...invalidProps("end", errors)}
            />
          </div>
        </RadioGroup>
        <FieldError field="end" errors={errors} t={t} />
      </fieldset>
      <p className="text-xs text-muted-foreground">{t("PLATFORM_ADMIN.BANNER_WHEN_NOTE")}</p>
    </Section>
  );
}

function ContentEditor({
  form,
  update,
  errors,
  t,
  saveAttempt,
}: Readonly<ISectionProps & { saveAttempt: number }>) {
  const textareaRef = useRef<HTMLTextAreaElement>(null);
  const [tab, setTab] = useState<"write" | "preview">("write");
  // A failed save with a content error goes back to Write, where the field the summary points to is.
  const [seenAttempt, setSeenAttempt] = useState(saveAttempt);
  if (saveAttempt !== seenAttempt) {
    setSeenAttempt(saveAttempt);
    if (errors.content) setTab("write");
  }
  return (
    <div>
      <p id="banner-content-label" className="text-sm font-semibold">
        {t("PLATFORM_ADMIN.BANNER_CONTENT")}
      </p>
      <Tabs
        value={tab}
        onValueChange={(value) => setTab(value as "write" | "preview")}
        className={cn(
          "mt-2 overflow-hidden rounded-md border",
          errors.content && "border-destructive",
        )}
      >
        <div className="flex flex-wrap items-center justify-between gap-2 border-b bg-muted/40 px-2 py-1.5">
          <TabsList className="h-9" aria-label={t("PLATFORM_ADMIN.BANNER_WRITE_OR_PREVIEW")}>
            <TabsTrigger value="write">{t("PLATFORM_ADMIN.BANNER_WRITE")}</TabsTrigger>
            <TabsTrigger value="preview">{t("PLATFORM_ADMIN.BANNER_PREVIEW")}</TabsTrigger>
          </TabsList>
          <BannerMarkdownToolbar
            textareaRef={textareaRef}
            value={form.content}
            onChange={(content) => update({ content })}
            disabled={tab !== "write"}
          />
        </div>
        <TabsContent value="write" className="mt-0">
          <Textarea
            ref={textareaRef}
            id={FIELD_IDS.content}
            rows={9}
            aria-labelledby="banner-content-label"
            className="resize-y rounded-none border-0 font-mono text-sm focus-visible:ring-0"
            value={form.content}
            placeholder={t("PLATFORM_ADMIN.BANNER_CONTENT_PLACEHOLDER")}
            onChange={(event) => update({ content: event.target.value })}
            {...invalidProps("content", errors, "banner-content-hint")}
          />
        </TabsContent>
        <TabsContent value="preview" className="mt-0 min-h-48 px-3.5 py-3">
          {form.content.trim() ? (
            <PlatformBannerMarkdown content={form.content} />
          ) : (
            <p className="text-sm italic text-muted-foreground">
              {t("PLATFORM_ADMIN.BANNER_NOTHING_TO_PREVIEW")}
            </p>
          )}
        </TabsContent>
      </Tabs>
      <div className="mt-1.5 flex justify-between gap-3">
        <p id="banner-content-hint" className="text-xs text-muted-foreground">
          {t("PLATFORM_ADMIN.BANNER_CONTENT_HINT")}
        </p>
        <Counter count={form.content.length} max={BANNER_LIMITS.content} t={t} />
      </div>
      <FieldError field="content" errors={errors} t={t} />
    </div>
  );
}

function DetailsSection(props: Readonly<ISectionProps & { saveAttempt: number }>) {
  const { form, update, errors, t } = props;
  return (
    <Section
      id="banner-details"
      title={
        <>
          {t("PLATFORM_ADMIN.BANNER_DETAILS_WINDOW")}{" "}
          <span className="text-xs font-medium text-muted-foreground">
            {t("PLATFORM_ADMIN.BANNER_OPTIONAL")}
          </span>
        </>
      }
      hint={t("PLATFORM_ADMIN.BANNER_DETAILS_WINDOW_HINT")}
      action={
        <Switch
          checked={form.hasDetails}
          onCheckedChange={(hasDetails) => update({ hasDetails })}
          aria-labelledby="banner-details"
        />
      }
    >
      {form.hasDetails && (
        <div className="space-y-4 border-t pt-4">
          <div>
            <Label htmlFor={FIELD_IDS.linkText} className="text-sm font-semibold">
              {t("PLATFORM_ADMIN.BANNER_LINK_TEXT")}
            </Label>
            <Input
              id={FIELD_IDS.linkText}
              className={cn("mt-2", errors.linkText && "border-destructive")}
              value={form.linkText}
              maxLength={BANNER_LIMITS.linkText}
              placeholder={t("PLATFORM_ADMIN.BANNER_LEARN_MORE")}
              onChange={(event) => update({ linkText: event.target.value })}
              {...invalidProps("linkText", errors)}
            />
            <FieldError field="linkText" errors={errors} t={t} />
          </div>
          <div>
            <Label htmlFor={FIELD_IDS.title} className="text-sm font-semibold">
              {t("PLATFORM_ADMIN.BANNER_TITLE")}
            </Label>
            <Input
              id={FIELD_IDS.title}
              className={cn("mt-2", errors.title && "border-destructive")}
              value={form.title}
              maxLength={BANNER_LIMITS.title}
              placeholder={t("PLATFORM_ADMIN.BANNER_TITLE_PLACEHOLDER")}
              onChange={(event) => update({ title: event.target.value })}
              {...invalidProps("title", errors)}
            />
            <FieldError field="title" errors={errors} t={t} />
          </div>
          <ContentEditor {...props} />
          <SwitchRow
            id="banner-auto-open"
            label={t("PLATFORM_ADMIN.BANNER_OPEN_AUTOMATICALLY")}
            hint={t("PLATFORM_ADMIN.BANNER_OPEN_AUTOMATICALLY_HINT")}
            checked={form.autoOpen}
            onChange={(autoOpen) => update({ autoOpen })}
          />
        </div>
      )}
    </Section>
  );
}

const STATUS_NOTES: Record<PlatformBannerStatus, string> = {
  Live: "PLATFORM_ADMIN.BANNER_NOTE_LIVE",
  Scheduled: "PLATFORM_ADMIN.BANNER_NOTE_SCHEDULED",
  Ended: "PLATFORM_ADMIN.BANNER_NOTE_ENDED",
  Off: "PLATFORM_ADMIN.BANNER_NOTE_OFF",
};

function Fact({ label, value }: Readonly<{ label: string; value: string }>) {
  return (
    <div className="flex justify-between gap-3">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="text-right">{value}</dd>
    </div>
  );
}

interface IPreviewProps {
  form: IBannerForm;
  dirty: boolean;
  lastSaved: string;
  t: TFunction;
}

function PreviewPanel({ form, dirty, lastSaved, t }: Readonly<IPreviewProps>) {
  const [tab, setTab] = useState<"banner" | "details">("banner");
  const start = startOf(form);
  const end = endOf(form);
  const status = bannerStatusAt(
    { isEnabled: form.isEnabled, startsAt: start?.toISOString(), endsAt: end?.toISOString() },
    new Date(),
  );
  const badge = STATUS_BADGES[status];
  const shownTab = form.hasDetails ? tab : "banner";
  const message = form.message.trim();

  const appsText = () => {
    if (isAllApps(form)) return t("PLATFORM_ADMIN.BANNER_ALL_APPS");
    if (form.apps.length === 0) return t("PLATFORM_ADMIN.BANNER_NO_APPS_PICKED");
    return PLATFORM_BANNER_APPS.filter((app) => form.apps.includes(app.id))
      .map((app) => t(app.labelKey))
      .join(", ");
  };
  const dateText = (mode: boolean, date: Date | null, unsetKey: string) => {
    if (!mode) return t(unsetKey);
    return date ? formatBannerDate(date.toISOString()) : t("PLATFORM_ADMIN.BANNER_NOT_SET");
  };
  const closableText = () => {
    if (!form.isClosable) return t("PLATFORM_ADMIN.BANNER_NO");
    const hours = reopenHoursOf(form);
    return hours
      ? t("PLATFORM_ADMIN.BANNER_YES_REOPENS", { hours: formatUiNumber(hours) })
      : t("PLATFORM_ADMIN.BANNER_YES");
  };
  let detailsText = t("PLATFORM_ADMIN.BANNER_NO");
  if (form.hasDetails) {
    detailsText = form.autoOpen
      ? t("PLATFORM_ADMIN.BANNER_DETAILS_YES_AUTO")
      : t("PLATFORM_ADMIN.BANNER_DETAILS_YES_LINK");
  }

  return (
    <aside
      aria-label={t("PLATFORM_ADMIN.BANNER_PREVIEW")}
      className="flex min-w-0 flex-col gap-3.5 lg:sticky lg:top-4 lg:self-start"
    >
      <Card>
        <CardContent className="p-4">
          <div className="flex items-center justify-between gap-2">
            <h2 className="text-sm font-semibold">{t("PLATFORM_ADMIN.BANNER_PREVIEW")}</h2>
            <Badge variant={badge.variant} className={cn("w-fit", badge.className)}>
              {t(STATUS_LABELS[status])}
            </Badge>
          </div>
          <p className="mt-1 text-xs text-muted-foreground">
            {t(STATUS_NOTES[status], { date: start ? formatBannerDate(start.toISOString()) : "" })}
          </p>
          <Tabs
            value={shownTab}
            onValueChange={(value) => setTab(value as "banner" | "details")}
            className="mt-3"
          >
            <TabsList
              className="grid w-full grid-cols-2"
              aria-label={t("PLATFORM_ADMIN.BANNER_WHAT_TO_PREVIEW")}
            >
              <TabsTrigger value="banner">{t("PLATFORM_ADMIN.BANNER_COLUMN_BANNER")}</TabsTrigger>
              <TabsTrigger value="details" disabled={!form.hasDetails}>
                {t("PLATFORM_ADMIN.BANNER_DETAILS_WINDOW")}
              </TabsTrigger>
            </TabsList>
            <TabsContent value="banner" className="mt-3">
              <div className="overflow-hidden rounded-md border">
                <PlatformBannerStrip
                  banner={{
                    type: form.type,
                    message: message || t("PLATFORM_ADMIN.BANNER_MESSAGE_PREVIEW_PLACEHOLDER"),
                    isClosable: form.isClosable,
                    details: form.hasDetails
                      ? {
                          linkText: form.linkText,
                          title: form.title,
                          content: form.content,
                          autoOpen: form.autoOpen,
                        }
                      : null,
                  }}
                  onOpenDetails={() => setTab("details")}
                />
                {/* A sketch of the app under the strip. */}
                <div
                  aria-hidden
                  className="flex items-center gap-2 border-b bg-background px-3 py-2.5"
                >
                  <div className="h-4 w-4 rounded-sm bg-primary" />
                  <div className="h-2 w-18 rounded-sm bg-muted" />
                </div>
                <div aria-hidden className="flex flex-col gap-2 bg-muted/40 p-3">
                  <div className="h-2 w-3/5 rounded-sm bg-muted" />
                  <div className="h-2 w-5/6 rounded-sm bg-muted" />
                  <div className="h-2 w-2/5 rounded-sm bg-muted" />
                </div>
              </div>
              <p className="mt-2 text-xs text-muted-foreground">
                {t("PLATFORM_ADMIN.BANNER_STACK_NOTE")}
              </p>
            </TabsContent>
            <TabsContent value="details" className="mt-3">
              <div className="flex justify-center rounded-md bg-slate-600 px-4 py-5">
                <PlatformBannerDetails
                  inline
                  className="w-full max-w-[25rem]"
                  details={{ title: form.title, content: form.content }}
                  titlePlaceholder={t("PLATFORM_ADMIN.BANNER_TITLE_PREVIEW_PLACEHOLDER")}
                />
              </div>
            </TabsContent>
          </Tabs>
          <p className="mt-2.5 text-xs text-muted-foreground">
            {dirty
              ? t("PLATFORM_ADMIN.BANNER_UNSAVED_CHANGES")
              : t("PLATFORM_ADMIN.BANNER_WHAT_USERS_SEE")}
          </p>
        </CardContent>
      </Card>
      <Card>
        <CardContent className="p-4">
          <dl className="space-y-1.5 text-sm">
            <Fact label={t("PLATFORM_ADMIN.BANNER_SHOWS_IN")} value={appsText()} />
            <Fact
              label={t("PLATFORM_ADMIN.BANNER_STARTS")}
              value={dateText(
                form.startMode === "at",
                start,
                "PLATFORM_ADMIN.BANNER_AS_SOON_AS_IT_IS_ON",
              )}
            />
            <Fact
              label={t("PLATFORM_ADMIN.BANNER_ENDS")}
              value={dateText(form.endMode === "at", end, "PLATFORM_ADMIN.BANNER_NO_END_DATE")}
            />
            <Fact label={t("PLATFORM_ADMIN.BANNER_USERS_CAN_CLOSE")} value={closableText()} />
            <Fact label={t("PLATFORM_ADMIN.BANNER_DETAILS_WINDOW")} value={detailsText} />
            <Fact label={t("PLATFORM_ADMIN.BANNER_LAST_SAVED")} value={lastSaved} />
          </dl>
        </CardContent>
      </Card>
    </aside>
  );
}

interface ISaveProblemProps {
  problem: SaveProblem | null;
  firstField: BannerField | undefined;
  summaryRef: RefObject<HTMLDivElement | null>;
  listPath: string;
  onReload: () => void;
  t: TFunction;
}

function SaveProblemMessage({
  problem,
  firstField,
  summaryRef,
  listPath,
  onReload,
  t,
}: Readonly<ISaveProblemProps>) {
  if (!problem) return null;
  let body: ReactNode;
  if (problem === "fields") {
    body = (
      <a
        href={firstField ? `#${FIELD_IDS[firstField]}` : undefined}
        className="underline underline-offset-2"
        onClick={(event) => {
          event.preventDefault();
          if (firstField) document.getElementById(FIELD_IDS[firstField])?.focus();
        }}
      >
        {t("PLATFORM_ADMIN.BANNER_FIX_FIELDS")}
      </a>
    );
  } else if (problem === "conflict") {
    body = (
      <>
        {t("PLATFORM_ADMIN.BANNER_EDIT_CONFLICT")}{" "}
        <Button type="button" variant="link" className="h-auto p-0 text-xs" onClick={onReload}>
          {t("PLATFORM_ADMIN.BANNER_RELOAD")}
        </Button>
      </>
    );
  } else if (problem === "gone") {
    body = (
      <>
        {t("PLATFORM_ADMIN.BANNER_NO_LONGER_EXISTS")}{" "}
        <Link to={listPath} className="underline underline-offset-2">
          {t("PLATFORM_ADMIN.BANNER_BACK_TO_BANNERS")}
        </Link>
      </>
    );
  } else {
    body =
      problem === "cap"
        ? t("PLATFORM_ADMIN.BANNER_CAP_REACHED")
        : t("PLATFORM_ADMIN.BANNER_COULD_NOT_SAVE");
  }
  return (
    <div
      ref={summaryRef}
      tabIndex={-1}
      role="alert"
      className="min-w-0 flex-[1_1_12rem] outline-none"
    >
      <Banner variant="destructive" className="mb-0">
        {body}
      </Banner>
    </div>
  );
}

const savedToastKey = (status: PlatformBannerStatus) => {
  if (status === "Live") return "PLATFORM_ADMIN.BANNER_SAVED_LIVE";
  if (status === "Scheduled") return "PLATFORM_ADMIN.BANNER_SAVED_SCHEDULED";
  return "PLATFORM_ADMIN.BANNER_SAVED_HIDDEN";
};

interface IEditorFormProps {
  banner: IPlatformBannerDetail | null;
  listPath: string;
  onReload: () => Promise<IPlatformBannerDetail | null>;
}

function BannerEditorForm({ banner, listPath, onReload }: Readonly<IEditorFormProps>) {
  const { t } = useT(I18N_MODULE);
  const navigate = useNavigate();
  const save = useSavePlatformBanner();
  const defaultLinkText = t("PLATFORM_ADMIN.BANNER_LEARN_MORE");
  const initial = () =>
    banner ? formFromBanner(banner, defaultLinkText) : emptyBannerForm(defaultLinkText);
  const [form, setForm] = useState<IBannerForm>(initial);
  const [saved, setSaved] = useState<IBannerForm>(initial);
  const [base, setBase] = useState<IPlatformBannerDetail | null>(banner);
  const [tried, setTried] = useState(false);
  const [serverErrors, setServerErrors] = useState<BannerFieldErrors>({});
  const [problem, setProblem] = useState<SaveProblem | null>(null);
  const summaryRef = useRef<HTMLDivElement>(null);
  const [focusSummary, setFocusSummary] = useState(0);

  useEffect(() => {
    if (focusSummary > 0) summaryRef.current?.focus();
  }, [focusSummary]);

  const localErrors = validateBannerForm(form);
  // Before the first Save only what the admin can already see is flagged: an over-long text and an end before the start.
  const shownLocal: BannerFieldErrors = tried
    ? localErrors
    : Object.fromEntries(
        Object.entries(localErrors).filter(([, key]) =>
          /TOO_LONG|END_BEFORE_START/.test(key ?? ""),
        ),
      );
  const errors: BannerFieldErrors = { ...serverErrors, ...shownLocal };
  const firstField = FIELD_ORDER.find((field) => errors[field]);
  const dirty = JSON.stringify(form) !== JSON.stringify(saved);

  const update = (patch: Partial<IBannerForm>) => {
    setForm((current) => ({ ...current, ...patch }));
    setServerErrors((current) => {
      const next = { ...current };
      (Object.keys(patch) as (keyof IBannerForm)[]).forEach((key) => {
        if (key in next) delete next[key as BannerField];
      });
      return next;
    });
  };

  const fail = (next: SaveProblem) => {
    setProblem(next);
    setFocusSummary((count) => count + 1);
  };

  const onSave = async () => {
    setTried(true);
    if (Object.keys(localErrors).length > 0) {
      fail("fields");
      return;
    }
    try {
      const result = await save.mutateAsync(
        toSaveRequest(form, base?.id ?? null, base?.version ?? null),
      );
      const status = result.banner.status;
      showSuccessToast({
        description: t(savedToastKey(status), {
          date: result.banner.startsAt ? formatBannerDate(result.banner.startsAt) : "",
        }),
      });
      await navigate(listPath);
    } catch (error) {
      const httpStatus = httpStatusOf(error);
      const body = (error as { errors?: Record<string, unknown> } | null)?.errors;
      if (httpStatus === 409) fail("conflict");
      else if (httpStatus === 404) fail("gone");
      else if (httpStatus === 400 && body && "Banners" in body) fail("cap");
      else if (httpStatus === 400) {
        const mapped = fieldErrorsFromServer(body, form);
        setServerErrors(mapped);
        fail(Object.keys(mapped).length > 0 ? "fields" : "failed");
      } else fail("failed");
    }
  };

  const onReloadClick = async () => {
    const fresh = await onReload();
    if (!fresh) return;
    const next = formFromBanner(fresh, defaultLinkText);
    setBase(fresh);
    setForm(next);
    setSaved(next);
    setTried(false);
    setServerErrors({});
    setProblem(null);
  };

  const shownProblem = problem === "fields" && !firstField ? null : problem;
  const lastSaved = base?.lastUpdatedDate
    ? formatBannerDate(base.lastUpdatedDate)
    : t("PLATFORM_ADMIN.BANNER_NOT_SAVED_YET");
  const sectionProps = { form, update, errors, t };

  return (
    <div className="mt-5 grid items-start gap-5 lg:grid-cols-[minmax(0,1fr)_minmax(0,24rem)]">
      <div className="flex min-w-0 flex-col gap-5">
        <BannerSection {...sectionProps} />
        <WhereSection {...sectionProps} />
        <WhenSection {...sectionProps} />
        <DetailsSection {...sectionProps} saveAttempt={focusSummary} />
        <Card>
          <CardContent className="p-0">
            <div className="p-5">
              <SwitchRow
                id="banner-enabled"
                label={t("PLATFORM_ADMIN.BANNER_SHOW_TO_USERS")}
                hint={t("PLATFORM_ADMIN.BANNER_SHOW_TO_USERS_HINT")}
                checked={form.isEnabled}
                onChange={(isEnabled) => update({ isEnabled })}
              />
            </div>
            <div className="flex flex-wrap items-center justify-end gap-2.5 border-t px-5 py-4">
              <SaveProblemMessage
                problem={shownProblem}
                firstField={firstField}
                summaryRef={summaryRef}
                listPath={listPath}
                onReload={() => void onReloadClick()}
                t={t}
              />
              <Button asChild variant="outline">
                <Link to={listPath}>{t("PLATFORM_ADMIN.BANNER_CANCEL")}</Link>
              </Button>
              <Button type="button" disabled={save.isPending} onClick={() => void onSave()}>
                {save.isPending && <Loader2 className="h-4 w-4 animate-spin" aria-hidden />}
                {t("PLATFORM_ADMIN.BANNER_SAVE")}
              </Button>
            </div>
          </CardContent>
        </Card>
      </div>
      <PreviewPanel form={form} dirty={dirty} lastSaved={lastSaved} t={t} />
    </div>
  );
}

/** Platform Admin › Banners › New banner, or › {name}: the form on the left, what users see on the right. */
export function PlatformBannerEditorPage() {
  const { t } = useT(I18N_MODULE);
  const { itemId, bannerId } = useParams();
  const listPath = `/app/${itemId}/platform-admin/banners`;
  const isNew = !bannerId;
  const query = usePlatformBanner(bannerId);
  const banner = query.data?.banner ?? null;

  const reload = async () => {
    const result = await query.refetch();
    return result.data?.banner ?? null;
  };

  let body: ReactNode;
  if (isNew) {
    body = <BannerEditorForm banner={null} listPath={listPath} onReload={reload} />;
  } else if (query.isLoading) {
    body = (
      <div className="mt-5 space-y-4" data-testid="platform-banner-loading">
        {["skeleton-1", "skeleton-2", "skeleton-3"].map((key) => (
          <Skeleton key={key} className="h-40 w-full" />
        ))}
      </div>
    );
  } else if (query.isError || !banner) {
    body =
      httpStatusOf(query.error) === 404 ? (
        <Banner
          variant="destructive"
          className="mt-5"
          title={t("PLATFORM_ADMIN.BANNER_NO_LONGER_EXISTS")}
        >
          <Link to={listPath} className="underline underline-offset-2">
            {t("PLATFORM_ADMIN.BANNER_BACK_TO_BANNERS")}
          </Link>
        </Banner>
      ) : (
        <Banner
          variant="destructive"
          className="mt-5"
          title={t("PLATFORM_ADMIN.BANNER_COULD_NOT_LOAD_ONE")}
        >
          <Button
            type="button"
            variant="link"
            className="h-auto p-0 text-xs"
            onClick={() => void query.refetch()}
          >
            {t("PLATFORM_ADMIN.BANNER_TRY_AGAIN")}
          </Button>
        </Banner>
      );
  } else {
    body = (
      <BannerEditorForm key={banner.id} banner={banner} listPath={listPath} onReload={reload} />
    );
  }

  const heading = isNew ? t("PLATFORM_ADMIN.NEW_BANNER") : t("PLATFORM_ADMIN.BANNER_EDIT_BANNER");
  const crumb = isNew
    ? t("PLATFORM_ADMIN.NEW_BANNER")
    : banner?.name || t("PLATFORM_ADMIN.BANNER_UNTITLED");

  return (
    <main className="p-4 md:p-6">
      <nav
        aria-label={t("PLATFORM_ADMIN.BANNER_BREADCRUMB")}
        className="mb-2 flex items-center gap-1.5 text-sm text-muted-foreground"
      >
        <Link to={listPath} className="text-primary hover:underline">
          {t("PLATFORM_ADMIN.BANNERS")}
        </Link>
        <span aria-hidden>/</span>
        <span>{crumb}</span>
      </nav>
      <PageHeader
        title={heading}
        description={t("PLATFORM_ADMIN.BANNER_EDITOR_DESCRIPTION")}
        className="mb-0"
      />
      {body}
    </main>
  );
}

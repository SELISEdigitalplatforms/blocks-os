import { useMemo, useState, type ReactNode } from "react";
import { Link } from "react-router";
import { SearchX, ShieldOff, TriangleAlert } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { FilterControls } from "@/components/filter-toolbar";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { showErrorToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import { useFeatureAccess } from "@/lib/feature-access/feature-access-context";
import {
  ApiVerificationTable,
  DESCRIPTION_IDS,
  MFA_NOTE_ID,
  NOTICE_ID,
  NOT_CONFIGURED_IDS,
  REASON_IDS,
} from "../../components/api-verification-table";
import {
  API_VERIFICATION_ERROR_KEYS,
  API_VERIFICATION_FEATURE,
  API_VERIFICATION_I18N_MODULE,
  CAPTCHA_SETTINGS_PATH,
  MFA_SETTINGS_PATH,
} from "../../constants/api-verification.constant";
import {
  useChangeApiVerificationRule,
  useGetApiVerification,
} from "../../hooks/use-api-verification";
import type {
  ApiVerificationField,
  IApiVerificationItem,
} from "../../models/api-verification.model";
import {
  filterApis,
  nextChoice,
  serviceLabel,
  servicesOf,
  sortApis,
} from "../../utils/api-verification-rows";

const ALL_SERVICES = "__all__";
const SKELETON_ROWS = ["a", "b", "c", "d", "e"];

/** The message of a refused save: the text of its `errors.code`, else a general one. */
const errorKeyOf = (error: unknown) => {
  const code = isErrorWithErrors(error) ? error.errors.code : undefined;
  return (
    (typeof code === "string" && API_VERIFICATION_ERROR_KEYS[code]) ||
    "API_VERIFICATION.ERROR_UNEXPECTED"
  );
};

/**
 * Secrets & Configs > API Verification (spec §4): which APIs need a captcha, an MFA code or both on
 * every call. Each switch saves at once; the last check going off deletes the rule.
 */
export function ApiVerificationPage() {
  const { t } = useT(API_VERIFICATION_I18N_MODULE);
  const { can, holdsAny } = useFeatureAccess();
  const { data, isLoading, isError, refetch } = useGetApiVerification();
  const { mutateAsync: change } = useChangeApiVerificationRule();
  const [search, setSearch] = useState("");
  const [service, setService] = useState("");
  const [busy, setBusy] = useState<ReadonlySet<string>>(new Set());

  const permissions = {
    canSave: can(API_VERIFICATION_FEATURE, "save"),
    canDelete: can(API_VERIFICATION_FEATURE, "delete"),
  };
  const availability = {
    captchaAvailable: data?.captchaAvailable ?? false,
    mfaAvailable: data?.mfaAvailable ?? false,
  };

  const apis = useMemo(() => sortApis(data?.apis ?? []), [data]);
  const services = useMemo(() => servicesOf(apis), [apis]);
  const visible = useMemo(() => filterApis(apis, search, service), [apis, search, service]);

  const onChange = async (api: IApiVerificationItem, field: ApiVerificationField, on: boolean) => {
    setBusy((current) => new Set(current).add(api.apiName));
    try {
      await change({ apiName: api.apiName, next: nextChoice(api, field, on) });
    } catch (error) {
      showErrorToast({ title: t("API_VERIFICATION.SAVE_FAILED"), errors: t(errorKeyOf(error)) });
    } finally {
      setBusy((current) => {
        const next = new Set(current);
        next.delete(api.apiName);
        return next;
      });
    }
  };

  const clearFilters = () => {
    setSearch("");
    setService("");
  };

  if (isLoading) {
    return (
      <div
        className="flex flex-col gap-2"
        aria-busy="true"
        aria-label={t("API_VERIFICATION.LOADING")}
      >
        {SKELETON_ROWS.map((row) => (
          <Skeleton key={row} className="h-12 w-full" />
        ))}
      </div>
    );
  }

  if (isError || !data) {
    return (
      <EmptyState
        icon={TriangleAlert}
        title={t("API_VERIFICATION.LOAD_FAILED_TITLE")}
        description={t("API_VERIFICATION.LOAD_FAILED_DESCRIPTION")}
        descriptionRole="alert"
        action={<Button onClick={() => refetch()}>{t("API_VERIFICATION.TRY_AGAIN")}</Button>}
      />
    );
  }

  if (apis.length === 0) {
    return (
      <EmptyState
        icon={ShieldOff}
        title={t("API_VERIFICATION.EMPTY_TITLE")}
        description={t("API_VERIFICATION.EMPTY_DESCRIPTION")}
      />
    );
  }

  const viewOnly = !permissions.canSave && !permissions.canDelete;
  const needsCaptcha = !availability.captchaAvailable && apis.some((api) => api.supportsCaptcha);
  const needsMfa = !availability.mfaAvailable && apis.some((api) => api.supportsMfa);

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-center">
        <FilterControls.SearchInput
          value={search}
          onChange={setSearch}
          placeholder={t("API_VERIFICATION.SEARCH")}
          className="w-full sm:w-64"
        />
        <Select
          value={service || ALL_SERVICES}
          onValueChange={(value) => setService(value === ALL_SERVICES ? "" : value)}
        >
          <SelectTrigger
            className="w-full sm:w-56"
            aria-label={t("API_VERIFICATION.SERVICE_FILTER")}
          >
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL_SERVICES}>{t("API_VERIFICATION.ALL_SERVICES")}</SelectItem>
            {services.map((name) => (
              <SelectItem key={name} value={name}>
                {serviceLabel(name)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>

      <div className="flex flex-col gap-1 text-sm text-medium-emphasis">
        {viewOnly && <p id={REASON_IDS["view-only"]}>{t("API_VERIFICATION.VIEW_ONLY")}</p>}
        {permissions.canSave && !permissions.canDelete && (
          <p id={REASON_IDS["needs-delete"]}>{t("API_VERIFICATION.NEEDS_DELETE")}</p>
        )}
        {!permissions.canSave && permissions.canDelete && (
          <p id={REASON_IDS["delete-only"]}>{t("API_VERIFICATION.DELETE_ONLY")}</p>
        )}
        {needsCaptcha && (
          <p id={NOT_CONFIGURED_IDS.requireCaptcha}>
            {t("API_VERIFICATION.CAPTCHA_NOT_CONFIGURED")}{" "}
            {holdsAny("captcha") && (
              <Link to={CAPTCHA_SETTINGS_PATH} relative="path" className="text-primary underline">
                {t("API_VERIFICATION.CAPTCHA_SETTINGS")}
              </Link>
            )}
          </p>
        )}
        {needsMfa && (
          <p id={NOT_CONFIGURED_IDS.requireMfa}>
            {t("API_VERIFICATION.MFA_NOT_ENABLED")}{" "}
            {holdsAny("mfa") && (
              <Link to={MFA_SETTINGS_PATH} relative="path" className="text-primary underline">
                {t("API_VERIFICATION.MFA_SETTINGS")}
              </Link>
            )}
          </p>
        )}
      </div>

      {visible.length === 0 ? (
        <EmptyState
          icon={SearchX}
          title={t("API_VERIFICATION.NO_MATCH_TITLE")}
          description={t("API_VERIFICATION.NO_MATCH_DESCRIPTION")}
          action={
            <Button variant="outline" onClick={clearFilters}>
              {t("API_VERIFICATION.CLEAR_FILTERS")}
            </Button>
          }
        />
      ) : (
        <ApiVerificationTable
          apis={visible}
          permissions={permissions}
          availability={availability}
          busy={busy}
          onChange={onChange}
        />
      )}

      <p id={NOTICE_ID} className="text-sm font-medium text-high-emphasis">
        {t("API_VERIFICATION.NOTICE")}
      </p>
      <dl className="flex flex-col gap-3 text-sm">
        <Description
          id={DESCRIPTION_IDS.requireCaptcha}
          term={t("API_VERIFICATION.COLUMN_CAPTCHA")}
        >
          {t("API_VERIFICATION.DESCRIPTION_CAPTCHA")}
        </Description>
        <Description id={DESCRIPTION_IDS.requireMfa} term={t("API_VERIFICATION.COLUMN_MFA")}>
          {t("API_VERIFICATION.DESCRIPTION_MFA")}{" "}
          <span id={MFA_NOTE_ID}>{t("API_VERIFICATION.MFA_NOTE")}</span>
        </Description>
        <Description
          id={DESCRIPTION_IDS.allowUserless}
          term={t("API_VERIFICATION.COLUMN_USERLESS")}
        >
          {t("API_VERIFICATION.DESCRIPTION_USERLESS")}
        </Description>
        <Description
          id={DESCRIPTION_IDS.allowBackground}
          term={t("API_VERIFICATION.COLUMN_BACKGROUND")}
        >
          {t("API_VERIFICATION.DESCRIPTION_BACKGROUND")}
        </Description>
      </dl>
    </div>
  );
}

function Description({
  id,
  term,
  children,
}: Readonly<{ id: string; term: string; children: ReactNode }>) {
  return (
    <div>
      <dt className="font-medium text-high-emphasis">{term}</dt>
      <dd id={id} className="text-medium-emphasis">
        {children}
      </dd>
    </div>
  );
}

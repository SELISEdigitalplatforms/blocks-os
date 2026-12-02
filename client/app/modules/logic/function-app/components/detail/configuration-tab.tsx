import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import {
  FUNCTION_APP_MODULE,
  OS_SECRETS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvUseStatus, readAs } from "@/modules/logic/function-app/components/detail/env-panels";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";
import type { IEnvUse } from "@/modules/logic/function-app/utils/code-scan";

const numberOrUndefined = (text: string) => {
  const value = Number(text);
  return text.trim() === "" || !Number.isFinite(value) || value <= 0 ? undefined : Math.round(value);
};

const EnvTable = ({ uses }: { uses: IEnvUse[] }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-5">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold">{t("ENV.USED_TITLE")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.USED_HINT")}</span>
          </div>
          <Button size="sm" variant="outline" asChild>
            <Link to={scoped(OS_SECRETS_PATH)}>{t("CONFIG.MANAGE")}</Link>
          </Button>
        </div>
        {uses.length === 0 ? (
          <p className="text-xs text-medium-emphasis">{t("ENV.NONE_USED")}</p>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("CONFIG.NAME")}</TableHead>
                <TableHead>{t("CONFIG.KIND")}</TableHead>
                <TableHead>{t("CONFIG.READ_AS")}</TableHead>
                <TableHead>{t("CONFIG.STATUS")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {uses.map((use) => (
                <TableRow key={`${use.kind}-${use.name}`}>
                  <TableCell>
                    <code className="font-mono text-xs">{use.name}</code>
                  </TableCell>
                  <TableCell>
                    <Badge variant={use.kind === "secret" ? "info" : "secondary"} className="w-fit rounded-md">
                      {use.kind === "config" ? t("ENV.CONFIG") : t("ENV.SECRET")}
                    </Badge>
                  </TableCell>
                  <TableCell>
                    <code className="font-mono text-xs text-medium-emphasis">{readAs(use)}</code>
                  </TableCell>
                  <TableCell>
                    <EnvUseStatus use={use} />
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </CardContent>
    </Card>
  );
};

const LimitsCard = ({ settings, onChange }: { settings: IFunctionSettings; onChange: (patch: Partial<IFunctionSettings>) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <div className="flex flex-col gap-1">
          <span className="text-base font-semibold">{t("CONFIG.LIMITS")}</span>
          <span className="text-xs text-medium-emphasis">{t("CONFIG.LIMITS_HINT")}</span>
        </div>
        <div className="grid gap-4 md:grid-cols-2">
          <div className="space-y-1.5">
            <Label htmlFor="fa-rate" className="text-xs">
              {t("CONFIG.RATE")}
            </Label>
            <Input
              id="fa-rate"
              type="number"
              min={1}
              value={settings.rateLimitPerMinute ?? ""}
              onChange={(event) => onChange({ rateLimitPerMinute: numberOrUndefined(event.target.value) })}
            />
            <p className="text-xs text-medium-emphasis">{t("CONFIG.RATE_HINT")}</p>
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="fa-body" className="text-xs">
              {t("CONFIG.BODY")}
            </Label>
            <Input
              id="fa-body"
              type="number"
              min={1}
              value={settings.bodyLimitBytes ? Math.round(settings.bodyLimitBytes / 1024) : ""}
              onChange={(event) => {
                const kb = numberOrUndefined(event.target.value);
                onChange({ bodyLimitBytes: kb === undefined ? undefined : kb * 1024 });
              }}
            />
            <p className="text-xs text-medium-emphasis">{t("CONFIG.BODY_HINT")}</p>
          </div>
        </div>
      </CardContent>
    </Card>
  );
};

interface IConfigurationTabProps {
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
  uses: IEnvUse[];
  onDelete: () => void;
}

/** Configuration: config and secrets the code reads, limits, middleware (tags, chain, skips), and delete. */
export const ConfigurationTab = ({ uses, settings, onChange, onDelete }: IConfigurationTabProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex flex-col gap-4">
      <EnvTable uses={uses} />
      <LimitsCard settings={settings} onChange={onChange} />
      <Card className="border-red-200">
        <CardContent className="flex flex-wrap items-center justify-between gap-3 p-5">
          <div className="flex flex-col gap-1">
            <span className="text-base font-semibold text-error">{t("CONFIG.DANGER")}</span>
            <span className="text-xs text-medium-emphasis">{t("CONFIG.DANGER_HINT")}</span>
          </div>
          <Button variant="outline" className="border-error text-error hover:bg-red-50" onClick={onDelete}>
            {t("DELETE.CONFIRM")}
          </Button>
        </CardContent>
      </Card>
    </div>
  );
};

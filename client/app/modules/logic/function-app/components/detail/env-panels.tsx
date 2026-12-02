import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { cn } from "@/lib/utils";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_APP_ROUTES,
  OS_SECRETS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import type { IEnvUse } from "@/modules/logic/function-app/utils/code-scan";

/** How a config or secret is read in code. */
export const readAs = (use: IEnvUse) => (use.kind === "config" ? `ctx.config.${use.name}` : `await ctx.secret("${use.name}")`);

const STATUS_KEY = (use: IEnvUse) => {
  if (use.isSet) return "ENV.SET";
  return use.kind === "config" ? "ENV.NO_VALUE" : "ENV.MISSING";
};

export const EnvUseStatus = ({ use }: { use: IEnvUse }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return <span className={cn("text-xs font-medium", use.isSet ? "text-green-700" : "text-warning-800")}>{t(STATUS_KEY(use))}</span>;
};

/** "Config and secrets used" (found in the file) and the tenant app facts. */
export const EnvironmentPanel = ({ uses, packageCount, maxPods }: { uses: IEnvUse[]; packageCount: number; maxPods: number | null }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  return (
    <>
      <Card>
        <CardContent className="flex flex-col gap-3 p-4">
          <div className="flex items-center justify-between gap-2">
            <span className="text-sm font-semibold">{t("ENV.USED_TITLE")}</span>
            <Link to={scoped(OS_SECRETS_PATH)} className="text-xs font-semibold text-primary hover:underline">
              {t("ENV.SECRETS_LINK")}
            </Link>
          </div>
          <p className="text-xs text-medium-emphasis">{t("ENV.USED_HINT")}</p>
          {uses.length === 0 && <p className="text-xs text-medium-emphasis">{t("ENV.NONE_USED")}</p>}
          <ul className="flex flex-col divide-y rounded-md border">
            {uses.map((use) => (
              <li key={`${use.kind}-${use.name}`} className="flex items-center justify-between gap-2 px-3 py-2">
                <code className="min-w-0 truncate font-mono text-xs">{readAs(use)}</code>
                <span className="flex shrink-0 items-center gap-2">
                  <Badge variant="secondary" className="rounded-md px-1.5 py-0 text-[10px]">
                    {use.kind === "config" ? t("ENV.CONFIG") : t("ENV.SECRET")}
                  </Badge>
                  <EnvUseStatus use={use} />
                </span>
              </li>
            ))}
          </ul>
          <p className="text-xs text-medium-emphasis">{t("ENV.SECRETS_MASKED")}</p>
        </CardContent>
      </Card>
      <Card>
        <CardContent className="flex flex-col gap-2 p-4 text-xs">
          <span className="text-sm font-semibold">{t("ENV.APP_TITLE")}</span>
          <div className="flex justify-between gap-2">
            <span className="text-medium-emphasis">{t("ENV.RUNTIME")}</span>
            <span>{t("ENV.RUNTIME_VALUE")}</span>
          </div>
          <div className="flex justify-between gap-2">
            <span className="text-medium-emphasis">{t("ENV.RUNS_IN")}</span>
            <span>{t("ENV.PODS", { count: maxPods ?? 1 })}</span>
          </div>
          <div className="flex justify-between gap-2">
            <span className="text-medium-emphasis">{t("ENV.PACKAGES")}</span>
            <Link to={scoped(FUNCTION_APP_ROUTES.PACKAGES)} className="font-semibold text-primary hover:underline">
              {t("ENV.PACKAGES_LINK", { count: packageCount })}
            </Link>
          </div>
        </CardContent>
      </Card>
    </>
  );
};

const BLOCKS_CLIENTS = [
  { key: "ENV.API_DATA", code: "ctx.blocks.data" },
  { key: "ENV.API_IAM", code: "ctx.blocks.iam" },
  { key: "ENV.API_MAIL", code: "ctx.blocks.mail" },
  { key: "ENV.API_NOTIFIER", code: "ctx.blocks.notifier" },
  { key: "ENV.API_STORAGE", code: "ctx.blocks.storage" },
  { key: "ENV.API_LOCALIZATION", code: "ctx.blocks.localization" },
];

/** "Blocks APIs": what `ctx.blocks` reaches. The allow list is set for the whole tenant app, not per function. */
export const BlocksApisPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-3 p-4">
        <span className="text-sm font-semibold">{t("ENV.APIS_TITLE")}</span>
        <p className="text-xs text-medium-emphasis">{t("ENV.APIS_HINT")}</p>
        <ul className="flex flex-col divide-y rounded-md border">
          {BLOCKS_CLIENTS.map((client) => (
            <li key={client.code} className="flex items-center justify-between gap-2 px-3 py-2 text-xs">
              <span>{t(client.key)}</span>
              <code className="font-mono text-medium-emphasis">{client.code}</code>
            </li>
          ))}
        </ul>
        <pre className="overflow-x-auto rounded-md bg-surface-app p-3 font-mono text-[11px]">
          {'const orders = await ctx.blocks.data.find("orders", { status: "open" });'}
        </pre>
        <p className="text-xs text-medium-emphasis">{t("ENV.APIS_REFUSED")}</p>
      </CardContent>
    </Card>
  );
};

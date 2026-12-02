import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Loader2, Send } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { EnvBadge } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { CallResult } from "@/modules/logic/function-app/components/call-result/call-result";
import { prettyJson, useFunctionCall } from "@/modules/logic/function-app/hooks/use-function-call";
import type { IFunctionCallResult } from "@/modules/logic/function-app/services/function-app.service";
import { ROUTE_METHODS } from "@/modules/logic/function-app/types/settings.types";
import { withCode } from "@/modules/logic/function-app/utils/rich";

interface ITestPanelProps {
  /** Method and path of the call to start from (the function's first route). */
  defaultMethod: string;
  defaultPath: string;
  /** The live commit, or null before the first deploy. */
  liveCommit: string | null;
  /** The editor holds code that is not live (unsaved, uncommitted or not deployed). */
  hasUndeployedCode: boolean;
  isDeployed: boolean;
  onOpenRun: (requestId: string) => void;
}

const DEFAULT_BODY = "{\n  \n}";

/** "Test": a real call of the deployed version, as a caller makes it; it shows up on the Runs tab. */
export const TestPanel = ({ defaultMethod, defaultPath, liveCommit, hasUndeployedCode, isDeployed, onOpenRun }: ITestPanelProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const call = useFunctionCall();
  const [method, setMethod] = useState(defaultMethod || "POST");
  const [path, setPath] = useState(defaultPath);
  const [body, setBody] = useState(DEFAULT_BODY);
  const [authorization, setAuthorization] = useState("");
  const [result, setResult] = useState<{ value: IFunctionCallResult; sentAt: number } | null>(null);

  const send = async () => {
    const sentAt = Date.now();
    try {
      const value = await call.mutateAsync({
        method,
        path: path.startsWith("/") ? path : `/${path}`,
        body: ["GET", "HEAD"].includes(method) ? undefined : body,
        headers: authorization.trim() ? { Authorization: authorization.trim() } : undefined,
      });
      setResult({ value, sentAt });
    } catch (error) {
      showErrorToast({ errors: error instanceof Error ? error.message : t("TEST.FAILED") });
    }
  };

  return (
    <div className="flex flex-col gap-3">
      {hasUndeployedCode && liveCommit && (
        <p className="rounded-md border border-warning-200 bg-warning-50 px-3 py-2 text-xs text-warning-800">
          {withCode(t("TEST.NOT_LIVE", { commit: shortId(liveCommit) }))}
        </p>
      )}
      {!isDeployed && (
        <p className="rounded-md border border-warning-200 bg-warning-50 px-3 py-2 text-xs text-warning-800">{t("TEST.NOT_DEPLOYED")}</p>
      )}
      <p className="flex flex-wrap items-center gap-1.5 text-xs text-medium-emphasis">
        <span>{t("TEST.CALLS_LIVE")}</span>
        <EnvBadge />
        {liveCommit && <code className="font-mono font-semibold text-primary">{shortId(liveCommit)}</code>}
      </p>
      <div className="flex gap-2">
        <Select value={method} onValueChange={setMethod}>
          <SelectTrigger className="w-28" aria-label={t("TEST.METHOD")}>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {ROUTE_METHODS.map((item) => (
              <SelectItem key={item} value={item}>
                {item}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Input aria-label={t("TEST.PATH")} className="font-mono" value={path} onChange={(event) => setPath(event.target.value)} />
      </div>
      {!["GET", "HEAD"].includes(method) && (
        <Textarea
          aria-label={t("TEST.BODY")}
          className="min-h-[120px] font-mono text-xs"
          value={body}
          onChange={(event) => setBody(event.target.value)}
        />
      )}
      <div className="space-y-1">
        <Label htmlFor="fa-test-auth" className="text-xs">
          {t("TEST.AUTHORIZATION")}
        </Label>
        <Input
          id="fa-test-auth"
          className="font-mono text-xs"
          placeholder={t("TEST.AUTHORIZATION_PLACEHOLDER")}
          value={authorization}
          onChange={(event) => setAuthorization(event.target.value)}
          autoComplete="off"
        />
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Button size="sm" variant="outline" onClick={() => setBody(prettyJson(body))}>
          {t("TEST.FORMAT")}
        </Button>
        <Button size="sm" className="ml-auto gap-1.5" onClick={() => send()} disabled={call.isPending || !isDeployed}>
          {call.isPending ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Send className="h-3.5 w-3.5" />}
          {t("TEST.SEND")}
        </Button>
      </div>
      <p className="text-xs text-medium-emphasis">{t("TEST.REAL_CALL")}</p>
      {result && <CallResult result={result.value} sentAt={result.sentAt} onOpenRun={onOpenRun} />}
    </div>
  );
};

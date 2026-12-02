import { useT } from "@seliseblocks/genesis-os";
import { Copy, Loader2, Send } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { BodyEditor } from "@/modules/logic/function-app/pages/playground-page/playground-body";
import { ROUTE_METHODS } from "@/modules/logic/function-app/types/settings.types";
import { hasBody, type IPlaygroundDraft } from "@/modules/logic/function-app/utils/playground";

interface IRequestCardProps {
  draft: IPlaygroundDraft;
  /** Changes when a call is loaded from a list, so the body editor starts from the new body. */
  bodyKey: number;
  sending: boolean;
  canSend: boolean;
  onChange: (patch: Partial<IPlaygroundDraft>) => void;
  onSend: () => void;
  onCopy: (kind: "curl" | "fetch") => void;
}

/** The request form: method, path, Send, and Body / Query / Headers / Call as. */
export const RequestCard = ({ draft, bodyKey, sending, canSend, onChange, onSend, onCopy }: Readonly<IRequestCardProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-5">
        <div className="flex gap-2">
          <Select value={draft.method} onValueChange={(method) => onChange({ method })}>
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
          <div className="flex min-w-0 flex-1 items-center rounded-md border border-input bg-background pl-3 text-sm">
            <span className="shrink-0 font-mono text-xs text-low-emphasis">{t("PLAYGROUND.PREFIX")}</span>
            <Input aria-label={t("TEST.PATH")} className="border-0 px-1 font-mono shadow-none focus-visible:ring-0" value={draft.path} onChange={(event) => onChange({ path: event.target.value })} />
          </div>
          <Button className="gap-1.5" onClick={onSend} disabled={sending || !canSend}>
            {sending ? <Loader2 className="h-4 w-4 animate-spin" /> : <Send className="h-4 w-4" />}
            <span>{t("TEST.SEND")}</span>
          </Button>
        </div>
        <Tabs defaultValue="body" className="flex flex-col gap-4">
          <TabsList className="w-full justify-start">
            <TabsTrigger value="body">{t("PLAYGROUND.BODY")}</TabsTrigger>
            <TabsTrigger value="query">{t("PLAYGROUND.QUERY")}</TabsTrigger>
            <TabsTrigger value="headers">{t("PLAYGROUND.HEADERS")}</TabsTrigger>
            <TabsTrigger value="auth">{t("OS_PAGES.CALL_AS")}</TabsTrigger>
          </TabsList>
          <TabsContent value="body">
            {hasBody(draft.method) ? <BodyEditor key={bodyKey} body={draft.body} onChange={(body) => onChange({ body })} /> : <p className="text-sm text-medium-emphasis">{t("PLAYGROUND.NO_BODY")}</p>}
          </TabsContent>
          <TabsContent value="query">
            <Input aria-label={t("PLAYGROUND.QUERY")} className="font-mono text-xs" placeholder={t("PLAYGROUND.QUERY_PLACEHOLDER")} value={draft.query} onChange={(event) => onChange({ query: event.target.value })} />
          </TabsContent>
          <TabsContent value="headers">
            <Textarea aria-label={t("PLAYGROUND.HEADERS")} className="min-h-[100px] font-mono text-xs" placeholder={t("PLAYGROUND.HEADERS_PLACEHOLDER")} value={draft.headers} onChange={(event) => onChange({ headers: event.target.value })} />
          </TabsContent>
          <TabsContent value="auth" className="flex flex-col gap-1.5">
            <Input aria-label={t("TEST.AUTHORIZATION")} className="font-mono text-xs" placeholder={t("TEST.AUTHORIZATION_PLACEHOLDER")} value={draft.authorization} onChange={(event) => onChange({ authorization: event.target.value })} autoComplete="off" />
            <p className="text-xs text-medium-emphasis">{t("PLAYGROUND.AUTH_HINT")}</p>
          </TabsContent>
        </Tabs>
        <div className="flex flex-wrap gap-2 border-t pt-4">
          <Button variant="outline" className="gap-1.5" onClick={() => onCopy("curl")}>
            <Copy className="h-4 w-4" />
            <span>{t("PLAYGROUND.COPY_CURL")}</span>
          </Button>
          <Button variant="outline" className="gap-1.5" onClick={() => onCopy("fetch")}>
            <Copy className="h-4 w-4" />
            <span>{t("PLAYGROUND.COPY_FETCH")}</span>
          </Button>
        </div>
      </CardContent>
    </Card>
  );
};

import { useT } from "@seliseblocks/genesis-os";
import { Braces, ClipboardPaste, Loader2, Save, Send, Square, Terminal } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useCallAddress } from "@/modules/logic/function-app/hooks/use-call-address";
import { HTTP_METHODS, addressOf, splitAddress, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IRequestBarProps {
  draft: IRequestDraft;
  sending: boolean;
  canSend: boolean;
  onChange: (patch: Partial<IRequestDraft>) => void;
  onSend: () => void;
  onStop: () => void;
  onSave: () => void;
  onCode: () => void;
  onCopyCurl: () => void;
  onImportCurl: () => void;
}

/** Method, address (`/orders/:id?x={{v}}`), Send / Stop, Save, Copy as code, Copy as curl and Import from curl. */
export const RequestBar = ({ draft, sending, canSend, onChange, onSend, onStop, onSave, onCode, onCopyCurl, onImportCurl }: Readonly<IRequestBarProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const prefix = useCallAddress("");
  const changeAddress = (text: string) => {
    const { path, params } = splitAddress(text);
    onChange(params ? { path, params } : { path });
  };
  return (
    <div className="flex flex-wrap gap-2">
      <Select value={draft.method} onValueChange={(method) => onChange({ method })}>
        <SelectTrigger className="w-28 font-mono text-xs font-bold" aria-label={t("PG.METHOD")}>
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {HTTP_METHODS.map((method) => (
            <SelectItem key={method} value={method}>
              {method}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      <div className="flex min-w-0 flex-1 items-center rounded-md border border-input bg-background pl-3">
        <span className="hidden shrink-0 truncate font-mono text-xs text-low-emphasis md:inline md:max-w-[40%]" title={prefix}>
          {prefix}
        </span>
        <input
          aria-label={t("PG.ADDRESS")}
          className="h-9 min-w-0 flex-1 bg-transparent px-1 font-mono text-xs outline-hidden"
          value={addressOf(draft)}
          onChange={(event) => changeAddress(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Enter" && canSend && !sending) onSend();
          }}
        />
      </div>
      {sending ? (
        <Button variant="outline" className="gap-1.5" onClick={onStop}>
          <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
          <Square className="h-3 w-3" aria-hidden="true" />
          <span>{t("PG.STOP")}</span>
        </Button>
      ) : (
        <Button className="gap-1.5" onClick={onSend} disabled={!canSend}>
          <Send className="h-4 w-4" aria-hidden="true" />
          <span>{t("PG.SEND")}</span>
        </Button>
      )}
      <Button variant="outline" className="gap-1.5" onClick={onSave}>
        <Save className="h-4 w-4" aria-hidden="true" />
        <span>{t("PG.SAVE")}</span>
      </Button>
      <Button variant="outline" size="icon" aria-label={t("PG.COPY_AS_CODE")} title={t("PG.COPY_AS_CODE")} onClick={onCode}>
        <Braces className="h-4 w-4" />
      </Button>
      <Button variant="outline" size="icon" aria-label={t("PG.COPY_AS_CURL")} title={t("PG.COPY_AS_CURL")} onClick={onCopyCurl}>
        <Terminal className="h-4 w-4" />
      </Button>
      <Button variant="outline" size="icon" aria-label={t("PG.IMPORT_CURL")} title={t("PG.IMPORT_CURL")} onClick={onImportCurl}>
        <ClipboardPaste className="h-4 w-4" />
      </Button>
    </div>
  );
};

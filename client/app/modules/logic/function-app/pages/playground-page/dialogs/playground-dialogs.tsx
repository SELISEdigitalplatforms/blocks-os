import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { AlertTriangle, Copy, Save } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { CodeArea } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import type { IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import type { ISavedFolder } from "@/modules/logic/function-app/types/playground.types";
import { MAX_CURL_CHARS, parseCurl, type CurlError } from "@/modules/logic/function-app/utils/playground/curl";
import { SNIPPET_LANGUAGES, type SnippetLanguage } from "@/modules/logic/function-app/utils/playground/snippets";

const NO_FOLDER = "-";

export interface ISaveChoice {
  name: string;
  folderId: string | null;
}

interface ISaveDialogProps {
  open: boolean;
  initialName: string;
  initialFolderId: string | null;
  folders: ISavedFolder[];
  saving: boolean;
  onClose: () => void;
  onSave: (choice: ISaveChoice) => void;
}

/** Save request: name and folder. Only the request is saved (like a curl command), for the whole team. */
export const SaveRequestDialog = ({ open, initialName, initialFolderId, folders, saving, onClose, onSave }: Readonly<ISaveDialogProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [name, setName] = useState(initialName);
  const [folderId, setFolderId] = useState(initialFolderId ?? NO_FOLDER);
  const valid = name.trim().length > 0 && name.trim().length <= 120;
  return (
    <Dialog open={open} onOpenChange={(value) => !value && onClose()}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{t("PG.SAVE_REQUEST")}</DialogTitle>
          <DialogDescription>{t("PG.SAVE_REQUEST_HINT")}</DialogDescription>
        </DialogHeader>
        <div className="flex flex-col gap-3">
          <div className="flex flex-col gap-1.5">
            <span className="text-sm font-medium">{t("PG.NAME")}</span>
            <Input aria-label={t("PG.REQUEST_NAME")} maxLength={120} value={name} onChange={(event) => setName(event.target.value)} />
          </div>
          <div className="flex flex-col gap-1.5">
            <span className="text-sm font-medium">{t("PG.FOLDER")}</span>
            <Select value={folderId} onValueChange={setFolderId}>
              <SelectTrigger aria-label={t("PG.FOLDER")}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={NO_FOLDER}>{t("PG.MY_SAVED")}</SelectItem>
                {folders.map((folder) => (
                  <SelectItem key={folder.id} value={folder.id}>
                    {t("PG.IN_FOLDER", { name: folder.name })}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <p className="text-xs text-medium-emphasis">{t("PG.SAVE_NO_TOKEN")}</p>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={onClose}>
            {t("PG.CANCEL")}
          </Button>
          <Button className="gap-1.5" disabled={!valid || saving} onClick={() => onSave({ name: name.trim(), folderId: folderId === NO_FOLDER ? null : folderId })}>
            <Save className="h-4 w-4" aria-hidden="true" />
            <span>{t("PG.SAVE")}</span>
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

const LANGUAGE_KEY: Record<SnippetLanguage, string> = {
  curl: "PG.LANG_CURL",
  fetch: "PG.LANG_FETCH",
  axios: "PG.LANG_AXIOS",
  csharp: "PG.LANG_CSHARP",
  python: "PG.LANG_PYTHON",
};

interface ICodeDialogProps {
  open: boolean;
  /** The snippet for a language; `withToken` puts the real token in (only when the tab has one). */
  codeFor: (language: SnippetLanguage, withToken: boolean) => string;
  hasToken: boolean;
  onClose: () => void;
}

/** Code for this request: curl, fetch, axios, C# HttpClient, Python requests. The token stays out unless asked for. */
export const CodeDialog = ({ open, codeFor, hasToken, onClose }: Readonly<ICodeDialogProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [language, setLanguage] = useState<SnippetLanguage>("curl");
  const [withToken, setWithToken] = useState(false);
  // curl never carries the token: the copy goes into chats and tickets.
  const tokenAllowed = hasToken && language !== "curl";
  const code = codeFor(language, withToken && tokenAllowed);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(code);
      showSuccessToast({ description: t("PG.COPIED") });
    } catch {
      showErrorToast({ errors: t("PG.COPY_FAILED") });
    }
  };
  return (
    <Dialog open={open} onOpenChange={(value) => !value && onClose()}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{t("PG.CODE_TITLE")}</DialogTitle>
          <DialogDescription>{t("PG.CODE_HINT")}</DialogDescription>
        </DialogHeader>
        <div className="inline-flex flex-wrap gap-1 rounded-md bg-muted p-1" role="tablist" aria-label={t("PG.CODE_LANGUAGE")}>
          {SNIPPET_LANGUAGES.map((item) => (
            <button
              key={item}
              type="button"
              role="tab"
              aria-selected={language === item}
              className={cn("rounded-sm px-3 py-1.5 text-sm", language === item ? "bg-background shadow-xs" : "text-medium-emphasis")}
              onClick={() => setLanguage(item)}
            >
              {t(LANGUAGE_KEY[item])}
            </button>
          ))}
        </div>
        <CodeArea label={t("PG.CODE_TITLE")} value={code} readOnly minRows={5} className="max-h-80" />
        {tokenAllowed && (
          <label className="flex items-center gap-2 text-sm" htmlFor="pg-code-token">
            <Checkbox id="pg-code-token" checked={withToken} onCheckedChange={(value) => setWithToken(value === true)} />
            <span>{t("PG.PUT_REAL_TOKEN")}</span>
          </label>
        )}
        <DialogFooter>
          <Button variant="outline" onClick={onClose}>
            {t("PG.CLOSE")}
          </Button>
          <Button className="gap-1.5" onClick={copy}>
            <Copy className="h-4 w-4" aria-hidden="true" />
            <span>{t("PG.COPY")}</span>
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

const CURL_ERROR_KEY: Record<CurlError, string> = {
  empty: "PG.CURL_EMPTY",
  notCurl: "PG.CURL_NOT_CURL",
  noUrl: "PG.CURL_NO_URL",
  badMethod: "PG.CURL_BAD_METHOD",
  unclosedQuote: "PG.CURL_UNCLOSED_QUOTE",
  tooLong: "PG.CURL_TOO_LONG",
};

interface ICurlImportDialogProps {
  open: boolean;
  /** Gets the request read from the command and the sign-in parts that were left out. */
  onImport: (patch: Partial<IRequestDraft>, removed: string[]) => void;
  onClose: () => void;
}

/** Import from curl: paste a command, get a new request. Authorization, Cookie and user:password are never imported. */
export const CurlImportDialog = ({ open, onImport, onClose }: Readonly<ICurlImportDialogProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState("");
  const [error, setError] = useState<CurlError | null>(null);
  const submit = () => {
    const result = parseCurl(text);
    if (result.ok) onImport(result.patch, result.removed);
    else setError(result.error);
  };
  return (
    <Dialog open={open} onOpenChange={(value) => !value && onClose()}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{t("PG.IMPORT_CURL")}</DialogTitle>
          <DialogDescription>{t("PG.IMPORT_CURL_HINT")}</DialogDescription>
        </DialogHeader>
        <CodeArea
          label={t("PG.IMPORT_CURL")}
          value={text}
          onChange={(value) => {
            setText(value.slice(0, MAX_CURL_CHARS + 1));
            setError(null);
          }}
          minRows={6}
          className="max-h-80"
        />
        {error && (
          <p role="alert" className="text-xs text-error">
            {t(CURL_ERROR_KEY[error])}
          </p>
        )}
        <DialogFooter>
          <Button variant="outline" onClick={onClose}>
            {t("PG.CANCEL")}
          </Button>
          <Button onClick={submit}>{t("PG.IMPORT")}</Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

/** "This calls the live version and can change data": asked before any non-GET call, Action or schedule run. */
export const ConfirmLiveCallDialog = ({ open, onConfirm, onCancel }: Readonly<{ open: boolean; onConfirm: (remember: boolean) => void; onCancel: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [remember, setRemember] = useState(false);
  return (
    <Dialog open={open} onOpenChange={(value) => !value && onCancel()}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle className="flex items-center gap-2">
            <AlertTriangle className="h-5 w-5 text-warning-600" aria-hidden="true" />
            <span>{t("PG.CONFIRM_TITLE")}</span>
          </DialogTitle>
          <DialogDescription>{t("PG.CONFIRM_TEXT")}</DialogDescription>
        </DialogHeader>
        <label className="flex items-center gap-2 text-sm" htmlFor="pg-confirm-remember">
          <Checkbox id="pg-confirm-remember" checked={remember} onCheckedChange={(value) => setRemember(value === true)} />
          <span>{t("PG.CONFIRM_REMEMBER")}</span>
        </label>
        <DialogFooter>
          <Button variant="outline" onClick={onCancel}>
            {t("PG.CANCEL")}
          </Button>
          <Button onClick={() => onConfirm(remember)}>{t("PG.SEND_ANYWAY")}</Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

import { useState } from "react";
import { Check, Copy } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

const COPIED_MS = 1500;

/** A code sample with a title and a Copy button. */
export const CodeBox = ({ title, code }: Readonly<{ title: string; code: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [copied, setCopied] = useState(false);

  const copy = async () => {
    try {
      await globalThis.navigator.clipboard.writeText(code);
      setCopied(true);
      setTimeout(() => setCopied(false), COPIED_MS);
    } catch {
      setCopied(false);
    }
  };

  return (
    <div className="wbx-codebox">
      <div className="wbx-codebox-head">
        <span>{title}</span>
        <button type="button" className="wb-icon-btn" style={{ marginLeft: "auto" }} title={t("GUIDE.COPY")} aria-label={t("GUIDE.COPY")} onClick={copy}>
          {copied ? <Check className="h-3.5 w-3.5" /> : <Copy className="h-3.5 w-3.5" />}
        </button>
      </div>
      <pre>
        <code>{code}</code>
      </pre>
    </div>
  );
};

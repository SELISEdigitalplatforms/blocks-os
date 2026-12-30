import { Link } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { isValidJSON, formatJSON } from "./utils";
import { MarkdownRenderer } from "@blocks-ai/shared/components/markdown-renderer";
type LmtQueryAgentChatItemProps = {
  time: string;
  message: string;
  type: "human" | "bot";
  streaming?: boolean;
  stopped?: boolean;
  creditsLink?: boolean;
};
const formatChatTimestamp = (timestamp?: string) => {
  if (!timestamp) return "";
  const date = new Date(timestamp);
  return date.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
};
const AiCreditsLink = () => {
  const { t } = useT("os.ai");
  const scopedPath = useScopedPath();
  return (
    <Link
      to={scopedPath("ai-credits")}
      className="text-sm font-medium text-primary underline-offset-4 hover:underline"
    >
      {t("LMT_QUERY_AGENT.OPEN_AI_CREDITS")}
    </Link>
  );
};
const StoppedNote = () => {
  const { t } = useT("os.ai");
  return <span className="text-xs text-low-emphasis">{t("LMT_QUERY_AGENT.STOPPED")}</span>;
};
export const LMTQueryAgentChatItem = ({
  message,
  type,
  time,
  streaming = false,
  stopped = false,
  creditsLink = false,
}: LmtQueryAgentChatItemProps) => {
  if (type === "human") {
    return (
      <div className="flex flex-col items-end gap-1">
        <span className="text-xs text-low-emphasis">{formatChatTimestamp(time)}</span>
        <div className="max-w-[80%] rounded-2xl rounded-tr-sm bg-primary px-4 py-2.5 text-sm text-primary-foreground">
          <p>{message}</p>
        </div>
      </div>
    );
  }
  if (!streaming && isValidJSON(message)) {
    const formattedJson = formatJSON(message);
    return (
      <div className="flex flex-col">
        <span className="text-xs text-low-emphasis">{formatChatTimestamp(time)}</span>
        <pre className="my-2 overflow-auto rounded-md border bg-muted p-3 font-mono text-sm">
          {formattedJson}
        </pre>
        {stopped && <StoppedNote />}
      </div>
    );
  }
  return (
    <div className="flex flex-col">
      <span className="text-xs text-low-emphasis">{formatChatTimestamp(time)}</span>
      <div className="my-0 py-0 text-sm text-high-emphasis">
        <MarkdownRenderer content={message} />
        {streaming && (
          <span
            aria-hidden="true"
            className="inline-block h-4 w-1.5 animate-pulse bg-current align-middle"
          />
        )}
      </div>
      {stopped && <StoppedNote />}
      {creditsLink && <AiCreditsLink />}
    </div>
  );
};

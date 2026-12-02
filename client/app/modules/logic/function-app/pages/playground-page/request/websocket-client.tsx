import { useEffect, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ArrowDown, ArrowUp, Plug, Search, Send, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useCallAddress } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { CodeArea, Segmented } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { fillPath, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { substitute } from "@/modules/logic/function-app/utils/playground/variables";
import { addressWithTenantKey } from "@/modules/logic/function-app/utils/tenant-key";

type SocketState = "idle" | "connecting" | "open" | "closed" | "failed";

interface ISocketMessage {
  id: number;
  direction: "sent" | "received";
  at: number;
  text: string;
}

const MAX_MESSAGES = 500;
const MAX_MESSAGE_BYTES = 64 * 1024;
const RECONNECT_MS = 2_000;

/**
 * `wss://host/api/fn/<path>?x-blocks-key=…` — a browser cannot set headers on a WebSocket, so the key goes in the query;
 * the browser adds its own cookies (sign-in by cookie on the same domain). No token is ever put in the address.
 */
export const socketAddress = (httpAddress: string, tenantKey: string) => addressWithTenantKey(httpAddress.replace(/^http/, "ws"), tenantKey);

const clock = (at: number) => new Date(at).toLocaleTimeString([], { hour12: false });

interface IWebSocketClientProps {
  draft: IRequestDraft;
  tenantKey: string;
  values: ReadonlyMap<string, string>;
  onChange: (patch: Partial<IRequestDraft>) => void;
  /** Called once a connection ends (for history). */
  onClosed: (summary: { sent: number; received: number; openedAt: number }) => void;
}

/** Connect / disconnect, send messages, and a message log with a filter. */
export const WebSocketClient = ({ draft, tenantKey, values, onChange, onClosed }: Readonly<IWebSocketClientProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const address = useCallAddress(substitute(fillPath(draft.path, draft.pathValues), values));
  const [state, setState] = useState<SocketState>("idle");
  const [messages, setMessages] = useState<ISocketMessage[]>([]);
  const [filter, setFilter] = useState("");
  const [format, setFormat] = useState<"json" | "text">("json");
  const [reconnect, setReconnect] = useState(true);
  const socket = useRef<WebSocket | null>(null);
  const wanted = useRef(false);
  const counter = useRef(0);
  const openedAt = useRef(0);
  const counts = useRef({ sent: 0, received: 0 });

  const log = (direction: ISocketMessage["direction"], text: string) => {
    counter.current += 1;
    counts.current[direction] += 1;
    const entry = { id: counter.current, direction, at: Date.now(), text };
    setMessages((current) => [...current, entry].slice(-MAX_MESSAGES));
  };

  const connect = () => {
    wanted.current = true;
    setState("connecting");
    const ws = new WebSocket(socketAddress(address, tenantKey));
    socket.current = ws;
    ws.onopen = () => {
      openedAt.current = Date.now();
      counts.current = { sent: 0, received: 0 };
      setState("open");
    };
    ws.onmessage = (event) => log("received", typeof event.data === "string" ? event.data : t("PG.BINARY_MESSAGE"));
    ws.onerror = () => setState("failed");
    ws.onclose = () => {
      socket.current = null;
      if (openedAt.current > 0) onClosed({ ...counts.current, openedAt: openedAt.current });
      openedAt.current = 0;
      setState((current) => (current === "failed" ? current : "closed"));
      if (wanted.current && reconnect) globalThis.setTimeout(reconnectIfWanted, RECONNECT_MS);
    };
  };

  function reconnectIfWanted() {
    if (wanted.current) connect();
  }

  const disconnect = () => {
    wanted.current = false;
    socket.current?.close();
  };

  useEffect(
    () => () => {
      wanted.current = false;
      socket.current?.close();
    },
    [],
  );

  const send = () => {
    const text = substitute(draft.body, values);
    if (!socket.current || state !== "open" || new TextEncoder().encode(text).length > MAX_MESSAGE_BYTES) return;
    socket.current.send(text);
    log("sent", text);
  };

  const shown = filter.trim() ? messages.filter((item) => item.text.toLowerCase().includes(filter.trim().toLowerCase())) : messages;
  const sentCount = messages.filter((item) => item.direction === "sent").length;
  const open = state === "open" || state === "connecting";

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="flex items-center gap-1.5 rounded-full bg-teal-100 px-3 py-1 text-xs font-semibold text-teal-800 dark:bg-teal-950 dark:text-teal-200">
          <Plug className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.WEBSOCKET")}</span>
        </span>
        <input
          aria-label={t("PG.ADDRESS")}
          className="h-9 min-w-0 flex-1 rounded-md border bg-background px-3 font-mono text-xs outline-hidden focus:border-primary"
          value={draft.path}
          disabled={open}
          onChange={(event) => onChange({ path: event.target.value })}
        />
        <output aria-live="polite" className={cn("rounded-full px-3 py-1 text-xs font-semibold", state === "open" ? "bg-green-100 text-green-800" : "bg-muted text-medium-emphasis")}>
          {t(`PG.WS_${state.toUpperCase()}`)}
        </output>
        {open ? (
          <Button variant="outline" className="gap-1.5" onClick={disconnect}>
            <X className="h-4 w-4" aria-hidden="true" />
            <span>{t("PG.DISCONNECT")}</span>
          </Button>
        ) : (
          <Button className="gap-1.5" disabled={!tenantKey} onClick={connect}>
            <Plug className="h-4 w-4" aria-hidden="true" />
            <span>{t("PG.CONNECT")}</span>
          </Button>
        )}
      </div>
      <div className="grid gap-3 lg:grid-cols-[minmax(0,1fr)_280px]">
        <div className="flex flex-col gap-2 rounded-md border p-3">
          <div className="flex items-center gap-2">
            <span className="text-xs font-semibold">{t("PG.MESSAGE_TO_SEND")}</span>
            <Segmented label={t("PG.MESSAGE_FORMAT")} value={format} onChange={setFormat} options={[{ value: "json", label: "JSON" }, { value: "text", label: t("PG.TEXT") }]} />
            <Button size="sm" className="ml-auto h-7 gap-1 text-xs" disabled={state !== "open"} onClick={send}>
              <Send className="h-3.5 w-3.5" aria-hidden="true" />
              <span>{t("PG.SEND")}</span>
            </Button>
          </div>
          <CodeArea label={t("PG.MESSAGE_TO_SEND")} minRows={3} value={draft.body} onChange={(body) => onChange({ body })} />
        </div>
        <div className="flex flex-col gap-2 rounded-md border p-3 text-xs">
          <span className="font-semibold">{t("PG.CONNECTION")}</span>
          <p className="text-medium-emphasis">{t("PG.WS_LIMITS")}</p>
          <label className="flex items-center gap-2" htmlFor={`ws-reconnect-${draft.id}`}>
            <Checkbox id={`ws-reconnect-${draft.id}`} checked={reconnect} onCheckedChange={(value) => setReconnect(value === true)} />
            <span>{t("PG.RECONNECT")}</span>
          </label>
          {state === "failed" && <p className="text-error">{t("PG.WS_FAILED_HINT")}</p>}
        </div>
      </div>
      <div className="flex flex-col gap-2">
        <div className="flex items-center gap-2">
          <span className="text-sm font-semibold">{t("PG.MESSAGES")}</span>
          <span className="text-xs text-medium-emphasis">{t("PG.MESSAGES_COUNT", { total: messages.length, sent: sentCount, received: messages.length - sentCount })}</span>
          <div className="ml-auto flex items-center gap-1 rounded-md border px-2">
            <Search className="h-3.5 w-3.5 text-low-emphasis" aria-hidden="true" />
            <input aria-label={t("PG.FILTER_MESSAGES")} placeholder={t("PG.FILTER_MESSAGES")} className="h-7 bg-transparent text-xs outline-hidden" value={filter} onChange={(event) => setFilter(event.target.value)} />
          </div>
          <Button size="sm" variant="outline" className="h-7 text-xs" onClick={() => setMessages([])}>
            {t("PG.CLEAR")}
          </Button>
        </div>
        <ol className="flex flex-col rounded-md border font-mono text-xs" aria-label={t("PG.MESSAGES")}>
          {shown.length === 0 && <li className="px-3 py-2 font-sans text-medium-emphasis">{t("PG.NO_MESSAGES")}</li>}
          {shown.map((item) => (
            <li key={item.id} className="flex items-start gap-3 border-b px-3 py-1.5 last:border-b-0">
              {item.direction === "sent" ? <ArrowUp className="h-3.5 w-3.5 text-primary" aria-hidden="true" /> : <ArrowDown className="h-3.5 w-3.5 text-success" aria-hidden="true" />}
              <span className="text-low-emphasis">{clock(item.at)}</span>
              <span className="min-w-0 flex-1 whitespace-pre-wrap break-all">{item.text}</span>
              <span className="font-sans text-low-emphasis">{t(item.direction === "sent" ? "PG.SENT" : "PG.RECEIVED")}</span>
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
};

import { useRef, useState, type PointerEvent as ReactPointerEvent, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { clampSplit, loadSplit, saveSplit } from "@/modules/logic/function-app/utils/playground/prefs";

const KEY_STEP = 5;

/** Request above, answer below, with a handle to move the line (mouse or arrow keys). The size is kept per user. */
export const SplitPane = ({ userId, top, bottom }: Readonly<{ userId: string | null; top: ReactNode; bottom: ReactNode }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [split, setSplit] = useState(() => loadSplit(userId));
  const box = useRef<HTMLDivElement>(null);

  const change = (value: number) => {
    const next = clampSplit(value);
    setSplit(next);
    saveSplit(userId, next);
  };

  const startDrag = (event: ReactPointerEvent<HTMLButtonElement>) => {
    const area = box.current?.getBoundingClientRect();
    if (!area) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    const move = (moveEvent: PointerEvent) => change(((moveEvent.clientY - area.top) / area.height) * 100);
    const stop = () => {
      globalThis.removeEventListener("pointermove", move);
      globalThis.removeEventListener("pointerup", stop);
    };
    globalThis.addEventListener("pointermove", move);
    globalThis.addEventListener("pointerup", stop);
  };

  return (
    <div ref={box} className="flex min-h-[640px] flex-1 flex-col lg:min-h-0">
      <div className="min-h-0 shrink-0 overflow-auto" style={{ flexBasis: `${split}%` }}>
        {top}
      </div>
      <button
        type="button"
        aria-label={t("PG.RESIZE")}
        className="group flex h-2 shrink-0 cursor-row-resize items-center justify-center border-y bg-surface-app"
        onPointerDown={startDrag}
        onKeyDown={(event) => {
          if (event.key === "ArrowUp") change(split - KEY_STEP);
          if (event.key === "ArrowDown") change(split + KEY_STEP);
        }}
      >
        <span className="h-0.5 w-8 rounded-full bg-border group-hover:bg-primary" aria-hidden="true" />
      </button>
      <div className="min-h-0 flex-1 overflow-auto">{bottom}</div>
    </div>
  );
};

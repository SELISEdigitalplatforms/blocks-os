import { useState, type ReactNode } from "react";
import { FunctionSquare, GripVertical, Lock } from "lucide-react";

export interface IOrderRow {
  name: string;
  /** "applies to: tag orders", "every function". */
  detail: string;
  highlight?: boolean;
  /** "Use for this function" check box; left out on the middleware file's own list. */
  use?: { checked: boolean; label: string; onChange: (use: boolean) => void };
}

interface IMiddlewareOrderListProps {
  label: string;
  rows: IOrderRow[];
  /** New sequence of names after a drop. */
  onReorder: (names: string[]) => void;
  /** The pinned first row (Platform sign-in check); not draggable. */
  pinned?: { name: string; detail: string; checkLabel?: string };
  /** "then create-order runs here", at the end (before) or the start (after, on error). */
  marker: { text: string; at: "start" | "end" };
  /** The ⋯ menu of a row. */
  menu?: (row: IOrderRow, index: number) => ReactNode;
  disabled?: boolean;
}

/** Moves `name` to just before `target` (or to the end when target is null). */
export const dropInto = (names: readonly string[], name: string, target: string | null): string[] => {
  const rest = names.filter((item) => item !== name);
  const at = target === null ? rest.length : rest.indexOf(target);
  if (at < 0) return [...names];
  return [...rest.slice(0, at), name, ...rest.slice(at)];
};

const Marker = ({ text }: Readonly<{ text: string }>) => (
  <li className="se-mw-marker">
    <FunctionSquare size={13} aria-hidden />
    <span>{text}</span>
  </li>
);

/**
 * The run order of one phase: rows dragged by their handle (or moved with the ⋯ menu), the pinned platform check, and
 * where the function runs. Order is shared by all functions, so a drop writes the new order to every middleware file.
 */
export const MiddlewareOrderList = ({ label, rows, onReorder, pinned, marker, menu, disabled }: Readonly<IMiddlewareOrderListProps>) => {
  const [dragged, setDragged] = useState<string | null>(null);
  const [over, setOver] = useState<string | null>(null);
  const names = rows.map((row) => row.name);
  const offset = pinned ? 1 : 0;

  const drop = (target: string | null) => {
    if (dragged && dragged !== target) {
      const next = dropInto(names, dragged, target);
      if (next.join("\n") !== names.join("\n")) onReorder(next);
    }
    setDragged(null);
    setOver(null);
  };

  return (
    <ol className="se-list" aria-label={label}>
      {marker.at === "start" && <Marker text={marker.text} />}
      {pinned && (
        <li className="se-mw-row">
          <Lock size={13} aria-hidden />
          <span className="se-mw-num">1</span>
          <span className="se-mw-name">
            <span>{pinned.name}</span>
            <span className="se-hint">{pinned.detail}</span>
          </span>
          {pinned.checkLabel && <input type="checkbox" checked disabled aria-label={pinned.checkLabel} />}
        </li>
      )}
      {rows.map((row, index) => (
        <li
          key={row.name}
          className="se-mw-row"
          data-highlight={row.highlight ?? false}
          data-drop={over === row.name && dragged !== row.name}
          draggable={!disabled}
          onDragStart={(event) => {
            event.dataTransfer.effectAllowed = "move";
            setDragged(row.name);
          }}
          onDragOver={(event) => {
            if (!dragged) return;
            event.preventDefault();
            setOver(row.name);
          }}
          onDragEnd={() => {
            setDragged(null);
            setOver(null);
          }}
          onDrop={(event) => {
            event.preventDefault();
            drop(row.name);
          }}
        >
          <GripVertical size={13} aria-hidden />
          <span className="se-mw-num">{index + 1 + offset}</span>
          <span className="se-mw-name">
            <span>{row.name}</span>
            <span className="se-hint">{row.detail}</span>
          </span>
          {row.use && (
            <input type="checkbox" checked={row.use.checked} aria-label={row.use.label} disabled={disabled} onChange={(event) => row.use?.onChange(event.target.checked)} />
          )}
          {menu?.(row, index)}
        </li>
      ))}
      {marker.at === "end" && (
        <li
          className="se-mw-marker"
          onDragOver={(event) => {
            if (dragged) event.preventDefault();
          }}
          onDrop={(event) => {
            event.preventDefault();
            drop(null);
          }}
        >
          <FunctionSquare size={13} aria-hidden />
          <span>{marker.text}</span>
        </li>
      )}
    </ol>
  );
};

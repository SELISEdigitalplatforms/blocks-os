import { useRef, useState, type KeyboardEvent, type PointerEvent } from "react";

/** Arrow-key step (px) when a sash has keyboard focus. */
const KEY_STEP = 16;

interface ISashProps {
  /** `vertical`: a line between left and right parts (drags along x). `horizontal`: between top and bottom (y). */
  orientation: "vertical" | "horizontal";
  label: string;
  /** Called while dragging with the distance from where the drag started (px, + = right/down). */
  onDrag: (delta: number) => void;
  /** Drag start, so the owner can remember the size it started from. */
  onDragStart: () => void;
  onDragEnd?: () => void;
  /** Double-click puts the default size back. */
  onReset: () => void;
}

/**
 * VS Code's sash: a 4px hit area on the border between two parts that shows a 2px accent line on hover and while
 * dragging. Arrow keys move it too.
 */
export const Sash = ({ orientation, label, onDrag, onDragStart, onDragEnd, onReset }: Readonly<ISashProps>) => {
  const start = useRef<number | null>(null);
  const [dragging, setDragging] = useState(false);
  const axis = (event: PointerEvent) => (orientation === "vertical" ? event.clientX : event.clientY);

  const begin = (event: PointerEvent<HTMLButtonElement>) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.currentTarget.setPointerCapture?.(event.pointerId);
    start.current = axis(event);
    setDragging(true);
    document.body.classList.add("wb-dragging");
    onDragStart();
  };

  const move = (event: PointerEvent<HTMLButtonElement>) => {
    if (start.current === null) return;
    onDrag(axis(event) - start.current);
  };

  const end = (event: PointerEvent<HTMLButtonElement>) => {
    if (start.current === null) return;
    event.currentTarget.releasePointerCapture?.(event.pointerId);
    start.current = null;
    setDragging(false);
    document.body.classList.remove("wb-dragging");
    onDragEnd?.();
  };

  const keyboard = (event: KeyboardEvent<HTMLButtonElement>) => {
    const back = orientation === "vertical" ? "ArrowLeft" : "ArrowUp";
    const forward = orientation === "vertical" ? "ArrowRight" : "ArrowDown";
    if (event.key !== back && event.key !== forward) return;
    event.preventDefault();
    onDragStart();
    onDrag(event.key === forward ? KEY_STEP : -KEY_STEP);
    onDragEnd?.();
  };

  return (
    <div className={`wb-sash wb-sash-${orientation === "vertical" ? "v" : "h"}`}>
      <button
        type="button"
        className="wb-sash-hit"
        aria-label={label}
        title={label}
        data-dragging={dragging}
        onPointerDown={begin}
        onPointerMove={move}
        onPointerUp={end}
        onPointerCancel={end}
        onDoubleClick={onReset}
        onKeyDown={keyboard}
      />
    </div>
  );
};

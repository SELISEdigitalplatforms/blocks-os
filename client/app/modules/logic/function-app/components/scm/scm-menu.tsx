import { useEffect, useRef, type ReactNode } from "react";

export interface IScmMenuItem {
  id: string;
  label: string;
  icon?: ReactNode;
  onSelect: () => void;
}

interface IScmMenuProps {
  open: boolean;
  onClose: () => void;
  items: readonly IScmMenuItem[];
  label: string;
}

/** A small VS Code style menu under its button; Escape or a click outside closes it. */
export const ScmMenu = ({ open, onClose, items, label }: Readonly<IScmMenuProps>) => {
  const ref = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return undefined;
    const onDown = (event: MouseEvent) => {
      if (!ref.current?.parentElement?.contains(event.target as Node)) onClose();
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose();
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    ref.current?.querySelector("button")?.focus();
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [open, onClose]);

  if (!open) return null;
  return (
    <div ref={ref} className="scm-menu" role="menu" aria-label={label}>
      {items.map((item) => (
        <button
          key={item.id}
          type="button"
          role="menuitem"
          className="scm-menu-item"
          onClick={() => {
            onClose();
            item.onSelect();
          }}
        >
          {item.icon}
          <span>{item.label}</span>
        </button>
      ))}
    </div>
  );
};

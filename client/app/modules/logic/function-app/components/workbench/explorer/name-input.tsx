import { useEffect, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

interface INameInputProps {
  label: string;
  initial?: string;
  hint?: string;
  /** Left padding (px) so the input lines up with the tree row it replaces. */
  indent: number;
  /** Most sub-folders here (shown with the "too deep" problem). */
  maxDepth: number;
  /** The problem with a typed name (an i18n key), or null when it can be used. */
  check: (text: string) => string | null;
  /** Returns true when done (the input closes). */
  onSubmit: (text: string) => Promise<boolean>;
  onCancel: () => void;
}

/** VS Code's inline name box in the explorer: Enter applies, Escape cancels, a problem shows under it. */
export const NameInput = ({ label, initial = "", hint, indent, maxDepth, check, onSubmit, onCancel }: Readonly<INameInputProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState(initial);
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  // A ref, not only state: Enter disables the input, which fires blur in the same tick with the old state.
  const working = useRef(false);
  useEffect(() => {
    input.current?.focus();
    input.current?.select();
  }, []);
  const problem = text.trim() ? check(text) : null;

  const submit = async () => {
    if (working.current || problem || !text.trim()) return;
    working.current = true;
    setBusy(true);
    const done = await onSubmit(text.trim());
    working.current = false;
    setBusy(false);
    if (done) onCancel();
  };

  return (
    <div className="wb-name-input" style={{ paddingLeft: indent }}>
      <input
        ref={input}
        className="wb-input"
        aria-label={label}
        aria-invalid={problem !== null}
        value={text}
        disabled={busy}
        onChange={(event) => setText(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter") submit().catch(() => undefined);
          if (event.key === "Escape") onCancel();
        }}
        onBlur={() => {
          if (working.current) return;
          if (text.trim() === initial || !text.trim() || problem) onCancel();
          else submit().catch(() => undefined);
        }}
      />
      {problem && (
        <span className="wb-input-note" data-error="true">
          {t(problem, { depth: maxDepth })}
        </span>
      )}
      {!problem && hint && <span className="wb-input-note">{hint}</span>}
    </div>
  );
};

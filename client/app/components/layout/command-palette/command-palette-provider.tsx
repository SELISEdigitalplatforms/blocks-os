import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from "react";
import { type NavSection } from "@/models/nav-models";
import { CommandPalette } from "./command-palette";

type CommandPaletteContextValue = {
  open: boolean;
  setOpen: (open: boolean) => void;
};

const CommandPaletteContext = createContext<CommandPaletteContextValue | null>(
  null,
);

/**
 * Owns the palette's open state and the Cmd/Ctrl+K shortcut, so the sidebar's
 * search button and any future trigger all drive the same dialog.
 */
export function CommandPaletteProvider({
  children,
  sections,
}: {
  children: ReactNode;
  /** Omitted by the console shell, which has no sidebar to mirror. */
  sections?: NavSection[];
}) {
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key.toLowerCase() === "k" && (event.metaKey || event.ctrlKey)) {
        event.preventDefault();
        setOpen((previous) => !previous);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  const value = useMemo(() => ({ open, setOpen }), [open]);

  return (
    <CommandPaletteContext.Provider value={value}>
      {children}
      <CommandPalette open={open} onOpenChange={setOpen} sections={sections} />
    </CommandPaletteContext.Provider>
  );
}

/** Returns a no-op opener outside a provider, so the console shell can omit it. */
export function useCommandPalette(): CommandPaletteContextValue {
  return (
    useContext(CommandPaletteContext) ?? { open: false, setOpen: () => undefined }
  );
}

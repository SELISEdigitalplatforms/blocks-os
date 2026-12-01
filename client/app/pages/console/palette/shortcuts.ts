import { type ShortcutChord } from "./types";
import { isApplePlatform } from "@/pages/console/keyboard-platform";

/** "⌘⇧H" on Apple platforms, "Ctrl+Shift+H" everywhere else. */
export function formatShortcut(shortcut: ShortcutChord): string {
  const key = shortcut.key.toUpperCase();
  if (isApplePlatform()) {
    return `${shortcut.mod ? "⌘" : ""}${shortcut.shift ? "⇧" : ""}${key}`;
  }
  return [shortcut.mod && "Ctrl", shortcut.shift && "Shift", key].filter(Boolean).join("+");
}

/** Whether a keydown is this chord. `mod` is Cmd on Apple platforms and Ctrl elsewhere. */
export function matchesShortcut(event: KeyboardEvent, shortcut: ShortcutChord): boolean {
  if (event.key.toLowerCase() !== shortcut.key.toLowerCase()) return false;
  if (event.shiftKey !== Boolean(shortcut.shift)) return false;

  const modPressed = isApplePlatform() ? event.metaKey : event.ctrlKey;
  return modPressed === shortcut.mod;
}

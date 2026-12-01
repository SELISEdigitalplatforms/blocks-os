import { useEffect, useState } from "react";

const CHAR_DELAY = 75; // ms between characters while typing
const IDLE_DELAY = 2200; // ms a finished phrase stays up before the next one starts

/**
 * Types `phrases` out one character at a time, pausing on each before moving to the next.
 *
 * Purely visual: it's `aria-hidden` and drawn over an empty input whose real `placeholder`
 * stays fixed, so assistive tech reads one stable hint instead of a string that changes every
 * 75ms. Mount it only while it should run — mounting restarts from the first phrase.
 */
export function TypewriterPlaceholder({ phrases }: { phrases: string[] }) {
  const [{ index, length }, setStep] = useState({ index: 0, length: 0 });
  const chars = Array.from(phrases[index % phrases.length] ?? "");
  const typing = length < chars.length;

  // One timer per step; every state change happens inside the timer callback, never in the
  // effect body, so a stale step is simply cancelled by the cleanup.
  useEffect(() => {
    const timer = window.setTimeout(
      () =>
        setStep(
          typing
            ? { index, length: length + 1 }
            : { index: (index + 1) % phrases.length, length: 0 },
        ),
      typing ? CHAR_DELAY : IDLE_DELAY,
    );
    return () => window.clearTimeout(timer);
  }, [index, length, typing, phrases.length]);

  return (
    <span
      aria-hidden
      className="pointer-events-none absolute inset-y-0 left-0 flex max-w-full items-center overflow-hidden whitespace-nowrap text-[15px] text-muted-foreground/70"
    >
      {chars.slice(0, length).join("")}
      <span className="ml-px inline-block h-[1.1em] w-px animate-caret-blink bg-primary" />
    </span>
  );
}

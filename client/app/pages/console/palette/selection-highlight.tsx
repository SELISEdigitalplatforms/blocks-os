import { useLayoutEffect, useRef } from "react";

/**
 * One primary tint that glides to whichever row is selected, rather than each row lighting up on
 * its own — the way a native menu's highlight moves. Render it as the first child of a
 * `relative` `CommandList`.
 *
 * cmdk tracks selection internally and never re-renders the palette for an arrow key, so this
 * watches the list for `data-selected` changes instead of hooking into React state. Placement
 * is written straight to the element's style, so a keystroke costs no render at all.
 */
export function SelectionHighlight() {
  const ref = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const highlight = ref.current;
    const list = highlight?.closest<HTMLElement>("[cmdk-list]");
    if (!highlight || !list) return;

    let placed = false;
    const place = () => {
      const item = list.querySelector<HTMLElement>('[cmdk-item][data-selected="true"]');
      if (!item) {
        highlight.style.opacity = "0";
        placed = false;
        return;
      }
      // The first placement — on open, or after the list empties — lands in place rather than
      // gliding in from the top of the list.
      highlight.style.transitionDuration = placed ? "" : "0ms";
      highlight.style.opacity = "1";
      highlight.style.transform = `translateY(${item.offsetTop}px)`;
      highlight.style.height = `${item.offsetHeight}px`;
      placed = true;
    };

    place();
    const observer = new MutationObserver(place);
    observer.observe(list, {
      subtree: true,
      childList: true,
      attributes: true,
      attributeFilter: ["data-selected"],
    });
    return () => observer.disconnect();
  }, []);

  return (
    <div
      ref={ref}
      aria-hidden
      data-slot="selection-highlight"
      className="pointer-events-none absolute left-2 right-2 top-0 rounded-sm bg-primary/[0.09] opacity-0 transition-[transform,height] duration-200 ease-[cubic-bezier(0.23,1,0.32,1)] motion-reduce:transition-none"
    />
  );
}

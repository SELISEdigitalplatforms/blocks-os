/**
 * The palette's own decoration — the frosted-glass panel, the checker field above the search, the
 * overlay's hairlines,
 * the drifting particles and the scope dot's breath — shipped with the component rather than
 * in a host stylesheet, so any app gets the same palette whatever its Tailwind setup. Rendered
 * inside the dialog: it is in the document exactly while the palette is open.
 *
 * Colours come from the host's `--primary` token. Under reduced motion the lines are simply
 * there, the particles hold still and nothing breathes.
 */
const CSS = `
.command-palette-field {
  position: absolute;
  inset: 0 0 auto;
  height: 56px;
  overflow: hidden;
  pointer-events: none;
  background-image: conic-gradient(
    from 90deg,
    hsl(var(--primary) / 0.12) 0deg 90deg,
    hsl(var(--primary) / 0.03) 90deg 180deg,
    hsl(var(--primary) / 0.12) 180deg 270deg,
    hsl(var(--primary) / 0.03) 270deg 360deg
  );
  background-size: 40px 40px;
  mask-image: linear-gradient(to bottom, #000 35%, transparent);
}
/* The panel as frosted glass: translucent, heavily blurred so the page text behind never
   competes with the commands, the host's card shadow when it has one. */
[role="dialog"].command-palette-glass {
  --radius-sm: 0.5rem;
  --radius-md: 0.75rem;
  --border: var(--frost-divider, 214 18% 82%);
  background: hsl(0 0% 100% / 0.74);
  box-shadow: var(
    --frost-ring,
    0 12px 28px -12px hsl(218 40% 20% / 0.28),
    0 30px 60px -30px hsl(218 45% 18% / 0.3)
  );
  -webkit-backdrop-filter: blur(24px) saturate(1.6);
  backdrop-filter: blur(24px) saturate(1.6);
}
.dark [role="dialog"].command-palette-glass,
:root[class~="dark"] [role="dialog"].command-palette-glass {
  background: hsl(218 30% 13% / 0.74);
}
@supports not ((backdrop-filter: blur(1px)) or (-webkit-backdrop-filter: blur(1px))) {
  [role="dialog"].command-palette-glass { background: hsl(var(--popover)); }
}
@media (prefers-reduced-transparency: reduce) {
  [role="dialog"].command-palette-glass {
    background: hsl(var(--popover));
    -webkit-backdrop-filter: none;
    backdrop-filter: none;
  }
}
.command-palette-overlay::before,
.command-palette-overlay::after {
  content: "";
  position: absolute;
  inset: 0;
  pointer-events: none;
  background-repeat: no-repeat;
  --palette-line: hsl(0 0% 100% / 0.08);
}
.command-palette-overlay::before {
  background-image:
    linear-gradient(var(--palette-line), var(--palette-line)),
    linear-gradient(var(--palette-line), var(--palette-line)),
    linear-gradient(var(--palette-line), var(--palette-line));
  background-size: 100% 1px;
  background-position: 0 20%, 0 50%, 0 80%;
  transform-origin: 50% 50%;
  animation: command-palette-draw-x 900ms cubic-bezier(0.23, 1, 0.32, 1) 80ms both;
}
.command-palette-overlay::after {
  background-image:
    linear-gradient(var(--palette-line), var(--palette-line)),
    linear-gradient(var(--palette-line), var(--palette-line)),
    linear-gradient(var(--palette-line), var(--palette-line));
  background-size: 1px 100%;
  background-position: 20% 0, 50% 0, 80% 0;
  transform-origin: 50% 0%;
  animation: command-palette-draw-y 1000ms cubic-bezier(0.23, 1, 0.32, 1) 200ms both;
}
.command-palette-particle {
  position: absolute;
  width: 2px;
  height: 2px;
  border-radius: 9999px;
  background: hsl(var(--primary) / 0.55);
  opacity: 0;
  animation: command-palette-drift 12s linear infinite;
}
.command-palette-breathe {
  animation: command-palette-breathe 3.2s ease-in-out infinite;
}
@keyframes command-palette-draw-x {
  from { transform: scaleX(0); opacity: 0; }
  to { transform: scaleX(1); opacity: 1; }
}
@keyframes command-palette-draw-y {
  from { transform: scaleY(0); opacity: 0; }
  to { transform: scaleY(1); opacity: 1; }
}
@keyframes command-palette-drift {
  0% { transform: translate(0, 0); opacity: 0; }
  20% { opacity: 1; }
  80% { opacity: 1; }
  100% { transform: translate(6px, -64px); opacity: 0; }
}
@keyframes command-palette-breathe {
  0%, 100% { opacity: 1; }
  50% { opacity: 0.35; }
}
@media (prefers-reduced-motion: reduce) {
  .command-palette-overlay::before,
  .command-palette-overlay::after,
  .command-palette-breathe {
    animation: none;
  }
  [role="dialog"].command-palette-glass *,
  [role="dialog"].command-palette-glass [data-state="open"] {
    animation: none;
    transition-duration: 0s;
  }
  .command-palette-particle {
    animation: none;
    opacity: 0.6;
  }
}
`;

export function PaletteStyles() {
  return <style data-command-palette-styles="">{CSS}</style>;
}

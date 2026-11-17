// Extra vitest setup of the localization module (registered after the shared one in vitest.config.ts): bundled English
// text, and the jsdom polyfills Radix UI and cmdk need. Everything is added only when absent, so other suites are
// unaffected.
import "./match-media";
import "@/modules/localization/i18n";
import { afterEach } from "vitest";

// Radix UI's modal primitives lock `document.body.style.pointerEvents = "none"` while open and restore it in an effect
// cleanup. A test aborted mid-interaction can skip that restore; reset it so one timeout cannot cascade into the next test.
afterEach(() => {
  document.body.style.pointerEvents = "";
});

if (typeof globalThis.ResizeObserver === "undefined") {
  globalThis.ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  } as unknown as typeof ResizeObserver;
}

if (!Element.prototype.scrollIntoView) {
  Element.prototype.scrollIntoView = () => {};
}
if (!Element.prototype.hasPointerCapture) {
  Element.prototype.hasPointerCapture = () => false;
}
if (!Element.prototype.setPointerCapture) {
  Element.prototype.setPointerCapture = () => {};
}
if (!Element.prototype.releasePointerCapture) {
  Element.prototype.releasePointerCapture = () => {};
}

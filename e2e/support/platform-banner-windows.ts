import { expect, type Page, type Response } from "@playwright/test";

/**
 * Platform banner windows that open by themselves after a login (blocks-os-net-react#408).
 *
 * A live banner whose details have `autoOpen` opens its window by itself once per banner version and browser
 * (`platform-banner:opened:{id}` in localStorage). The window is a modal: while it is open the console behind it is
 * hidden from the accessibility tree, so a login that lands on the console cannot see its heading or user menu.
 * Banners are live data that platform admins publish on the shared dev host at any time, so the login helpers close
 * these windows the way a user does (Close), once, right after the login. The session saved after the login keeps the
 * "opened" record, so later tests do not see the window again.
 *
 * Only real answers from the server count. Answers a test fulfils itself (`page.route`, as the banner display specs do)
 * have no server address and are left alone, so those specs still see their own windows.
 */
const GET_ACTIVE = /\/api\/os\/PlatformBanners\/GetActive/i;

interface IActiveBanner {
  id: string;
  version: number;
  details?: { title?: string | null; autoOpen?: boolean | null } | null;
}

const openedKey = (id: string) => `platform-banner:opened:${id}`;
const closedKey = (id: string) => `platform-banner:closed:${id}`;

export interface IPlatformBannerWindowWatch {
  /** Closes the windows the server's live banners opened by themselves on this page. Safe to call more than once. */
  close: () => Promise<void>;
  /** Stops listening. */
  stop: () => void;
}

export function watchPlatformBannerWindows(page: Page): IPlatformBannerWindowWatch {
  const autoOpen = new Map<string, IActiveBanner>();
  const handled = new Set<string>();
  let answered = false;
  // What this browser had already recorded before the login: those windows do not open again.
  const openedBefore = page
    .context()
    .storageState()
    .then(
      (state) =>
        new Map(
          state.origins.flatMap((origin) =>
            origin.localStorage.map((item) => [item.name, item.value] as const),
          ),
        ),
      () => new Map<string, string>(),
    );

  const onResponse = async (response: Response) => {
    if (!GET_ACTIVE.test(response.url())) return;
    try {
      if ((await response.serverAddr()) === null) return;
      answered = true;
      if (response.status() !== 200) return;
      const body = (await response.json()) as { banners?: IActiveBanner[] | null };
      for (const banner of body?.banners ?? []) {
        if (banner?.details?.autoOpen && banner.details.title) autoOpen.set(banner.id, banner);
      }
    } catch {
      // A body that cannot be read opens no window.
    }
  };
  page.on("response", onResponse);

  const close = async () => {
    // The console asks for the live banners as soon as the session is known; wait for that answer, not for a fixed time.
    await expect
      .poll(() => answered, { timeout: 15_000 })
      .toBe(true)
      .catch(() => undefined);
    for (const banner of autoOpen.values()) {
      if (handled.has(banner.id)) continue;
      handled.add(banner.id);
      const window = page.getByRole("dialog", { name: banner.details?.title ?? "", exact: true });
      if (!(await window.isVisible().catch(() => false))) {
        // Opened by itself, or closed, before this login in this browser: it does not open again.
        const before = await openedBefore;
        const version = String(banner.version);
        if (
          before.get(openedKey(banner.id)) === version ||
          before.get(closedKey(banner.id)) === version
        ) {
          continue;
        }
        // The window is loaded lazily after the answer; one at a time, in the stack's order.
        if (
          !(await window.waitFor({ state: "visible", timeout: 10_000 }).then(
            () => true,
            () => false,
          ))
        )
          continue;
      }
      await window.getByRole("button", { name: "Close", exact: true }).last().click();
      await expect(window).toBeHidden({ timeout: 10_000 });
    }
  };

  return { close, stop: () => page.off("response", onResponse) };
}

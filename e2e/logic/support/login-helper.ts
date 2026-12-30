import { expect, type Page } from "@playwright/test"
import { watchPlatformBannerWindows } from "./platform-banner-windows"
import { e2eBaseUrl, e2eCredentials } from "./env"

function oidcEmailField(page: Page) {
  return page.locator("#oidc-email").or(page.getByRole("textbox", { name: "Work Email" }))
}

function oidcPasswordField(page: Page) {
  return page.locator("#oidc-password").or(page.getByRole("textbox", { name: "Password" }))
}

const consoleHeading = (page: Page) =>
  page.getByRole("heading", {
    name: /Your Blocks Projects|Welcome to SELISE Blocks/,
  })

/**
 * True when the genesis-os project guard shows that the session can no longer be used: "Your session has
 * ended" (IAM refused the refresh token), "Couldn't return to the console" or "Couldn't open <project>".
 * None of them recovers by itself; the caller needs a fresh login. Same check as
 * e2e/localization/support/login-helper.ts (f5ea85a7). Seen in logic on 2026-12-04 (full-after-logic,
 * data-action-rest) after a long test left the saved session's refresh token unusable.
 */
export async function isSessionEndedScreen(page: Page): Promise<boolean> {
  return page
    .getByRole("heading", {
      name: /^(Your session has ended|Couldn't return to the console|Couldn't open .+)$/,
    })
    .first()
    .isVisible({ timeout: 1_000 })
    .catch(() => false)
}

/** True when the page is the product login gate or OIDC credential form. */
export async function isLoginSurface(page: Page): Promise<boolean> {
  if (
    await page
      .getByRole("button", { name: "Log in to your account" })
      .isVisible({ timeout: 500 })
      .catch(() => false)
  ) {
    return true
  }

  if (await oidcEmailField(page).isVisible({ timeout: 500 }).catch(() => false)) {
    return true
  }

  try {
    if (/\/login\/?$/i.test(new URL(page.url()).pathname)) return true
  } catch {
    // ignore invalid URL
  }

  return false
}

async function fillCredentialsAndSubmit(page: Page) {
  const { email, password } = e2eCredentials()
  const emailField = oidcEmailField(page)
  await emailField.fill(email)
  const passwordField = oidcPasswordField(page)
  await expect(passwordField).toBeVisible({ timeout: 10_000 })
  await passwordField.fill(password)
  await page.getByRole("button", { name: "Login", exact: true }).click()
}

async function loginThroughOidcSteps(
  page: Page,
  options: { loginPath?: string } | undefined,
  onLanded: () => Promise<void>,
) {
  const base = e2eBaseUrl()
  const loginPath = options?.loginPath ?? `${base}/login`

  await page.goto(loginPath, { waitUntil: "domcontentloaded" })

  for (let attempt = 0; attempt < 3; attempt++) {
    if (await consoleHeading(page).isVisible({ timeout: 3_000 }).catch(() => false)) {
      return
    }

    // Dead session (guard screen, see isSessionEndedScreen): drop its cookies and start the login again.
    if (await isSessionEndedScreen(page)) {
      await page.context().clearCookies()
      await page.goto(loginPath, { waitUntil: "domcontentloaded" })
      continue
    }

    const loginButton = page.getByRole("button", { name: "Log in to your account" })
    if (await loginButton.isVisible({ timeout: 3_000 }).catch(() => false)) {
      try {
        await loginButton.click({ timeout: 8_000 })
      } catch {
        if (await consoleHeading(page).isVisible({ timeout: 3_000 }).catch(() => false)) return
        await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
        continue
      }

      const emailField = oidcEmailField(page)
      await Promise.race([
        emailField.waitFor({ state: "visible", timeout: 30_000 }),
        consoleHeading(page).waitFor({ state: "visible", timeout: 30_000 }),
        page.waitForURL(/\/app\/console/, { timeout: 30_000 }),
      ]).catch(() => {})

      if (await consoleHeading(page).isVisible().catch(() => false)) {
        return
      }

      if (await emailField.isVisible().catch(() => false)) {
        await fillCredentialsAndSubmit(page)
        await page.waitForURL(/\/app\/console/, { timeout: 45_000 })
        return
      }

      await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
      continue
    }

    await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
  }

  await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
  await onLanded()
  await expect(consoleHeading(page)).toBeVisible({ timeout: 30_000 })
}

/**
 * Signs in and lands on the console. Platform banner windows that open by themselves after the login
 * (blocks-os-net-react#408) are closed, so they do not cover the console; see platform-banner-windows.ts.
 */
export async function loginThroughOidc(page: Page, options?: { loginPath?: string }) {
  const bannerWindows = watchPlatformBannerWindows(page)
  try {
    await loginThroughOidcSteps(page, options, bannerWindows.close)
    await bannerWindows.close()
  } finally {
    bannerWindows.stop()
  }
}

/**
 * Land on the product console; re-run OIDC when the saved session expired.
 * Idempotent when already authenticated.
 */
export async function ensureAuthenticated(page: Page) {
  const base = e2eBaseUrl()
  await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })

  if (await consoleHeading(page).isVisible({ timeout: 15_000 }).catch(() => false)) {
    return
  }

  // The guard's "Your session has ended" screen keeps showing while the dead cookies are there: drop them
  // first, then log in from scratch (as localization's loginAfterSessionEnded does).
  if (await isSessionEndedScreen(page)) await page.context().clearCookies()

  await loginThroughOidc(page)
  await expect(consoleHeading(page)).toBeVisible({ timeout: 30_000 })
}

export async function ensureAuthenticatedOnCurrentOrigin(page: Page) {
  const href = page.url()
  if (!/^https?:/.test(href)) {
    await ensureAuthenticated(page)
    return
  }

  const origin = new URL(href).origin
  await page.goto(`${origin}/app/console`, { waitUntil: "domcontentloaded" })

  if (await consoleHeading(page).isVisible({ timeout: 15_000 }).catch(() => false)) {
    return
  }

  await loginThroughOidc(page, { loginPath: `${origin}/login` })
  await expect(consoleHeading(page)).toBeVisible({ timeout: 30_000 })
}

export async function loginFresh(page: Page) {
  await loginThroughOidc(page, { loginPath: e2eBaseUrl() })
}

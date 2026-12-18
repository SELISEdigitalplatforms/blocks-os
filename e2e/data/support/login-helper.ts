import { expect, type Page } from "@playwright/test"
import { watchPlatformBannerWindows } from "./platform-banner-windows"
import { dismissSessionConflictIfPresent } from "./session-conflict"
import { e2eBaseUrl, e2eCredentials } from "./env"
import { waitVisible } from "./wait-visible"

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

const authenticatingButton = (page: Page) =>
  page.getByRole("button", { name: /Authenticating/i })

/** True when the page is the product login gate or OIDC credential form. */
export async function isLoginSurface(page: Page): Promise<boolean> {
  if (await waitVisible(page.getByRole("button", { name: "Log in to your account" }), 500)) {
    return true
  }

  if (await waitVisible(oidcEmailField(page), 500)) {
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
  const login = page.getByRole("button", { name: "Login", exact: true })
  await expect(login).toBeEnabled({ timeout: 10_000 })
  await login.click()
}

async function waitForConsoleAfterOidc(page: Page, timeoutMs = 60_000): Promise<boolean> {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    if (await waitVisible(consoleHeading(page), 500)) {
      return true
    }
    try {
      if (/\/app\/console\/?$/i.test(new URL(page.url()).pathname)) {
        if (await waitVisible(consoleHeading(page), 5_000)) {
          return true
        }
      }
    } catch {
      // ignore
    }

    // IAM sometimes sticks on "Authenticating…" / Validating Credentials.
    const stuck = await waitVisible(authenticatingButton(page), 400)
    if (stuck && Date.now() + 25_000 < deadline) {
      // Give a short grace, then abort and let caller retry.
      const cleared = await authenticatingButton(page)
        .waitFor({ state: "hidden", timeout: 25_000 })
        .then(() => true)
        .catch(() => false)
      if (!cleared) return false
      continue
    }

    await page.waitForTimeout(500)
  }
  return false
}

async function loginThroughOidcSteps(
  page: Page,
  options: { loginPath?: string } | undefined,
  onLanded: () => Promise<void>,
) {
  // When loginPath is an absolute OS (or other) URL, keep retries on that origin.
  // Falling back to e2eBaseUrl() mid-flow sent OS teardown to the Data landing page.
  const base = options?.loginPath?.startsWith("http")
    ? new URL(options.loginPath).origin
    : e2eBaseUrl()
  const loginPath = options?.loginPath ?? `${base}/login`

  await page.goto(loginPath, { waitUntil: "domcontentloaded" })

  for (let attempt = 0; attempt < 4; attempt++) {
    if (await waitVisible(consoleHeading(page), 3_000)) {
      return
    }

    const loginButton = page.getByRole("button", { name: "Log in to your account" })
    if (await waitVisible(loginButton, 3_000)) {
      try {
        await loginButton.click({ timeout: 8_000 })
      } catch {
        if (await waitVisible(consoleHeading(page), 3_000)) return
        await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
        continue
      }

      const emailField = oidcEmailField(page)
      await Promise.race([
        emailField.waitFor({ state: "visible", timeout: 30_000 }),
        consoleHeading(page).waitFor({ state: "visible", timeout: 30_000 }),
        page.waitForURL(/\/app\/console/, { timeout: 30_000, waitUntil: "domcontentloaded" }),
      ]).catch(() => {})

      if (await consoleHeading(page).isVisible().catch(() => false)) {
        return
      }

      if (await emailField.isVisible().catch(() => false)) {
        await fillCredentialsAndSubmit(page)
        if (await waitForConsoleAfterOidc(page, 60_000)) return
        // Stuck authenticating — hard reload the login flow and retry.
        await page.goto(loginPath, { waitUntil: "domcontentloaded" })
        continue
      }

      await page.goto(`${base}/app/console`, { waitUntil: "domcontentloaded" })
      continue
    }

    // Already on OIDC form (no gate button).
    if (await waitVisible(oidcEmailField(page), 1_500)) {
      await fillCredentialsAndSubmit(page)
      if (await waitForConsoleAfterOidc(page, 60_000)) return
      await page.goto(loginPath, { waitUntil: "domcontentloaded" })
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
  await dismissSessionConflictIfPresent(page)

  if (await waitVisible(consoleHeading(page), 15_000)) {
    return
  }

  await loginThroughOidc(page)
  await dismissSessionConflictIfPresent(page)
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
  await dismissSessionConflictIfPresent(page)

  if (await waitVisible(consoleHeading(page), 15_000)) {
    return
  }

  await loginThroughOidc(page, { loginPath: `${origin}/login` })
  await dismissSessionConflictIfPresent(page)
  await expect(consoleHeading(page)).toBeVisible({ timeout: 30_000 })
}

export async function loginFresh(page: Page) {
  await loginThroughOidc(page, { loginPath: e2eBaseUrl() })
}

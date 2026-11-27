import { expect, type Locator, type Page } from "@playwright/test";
import { openSecretManagement } from "../../../support/os-helpers";

/** The dialog and the empty-state CTA share the name "Add provider", so every field lookup is scoped. */
const dialog = (page: Page): Locator => page.getByRole("dialog");

const IDP_HEADER = "x-blocks-idp";

// "JWKS URL" labels both the key-source radio and the URL field, so lookups
// use the role: textbox for the field, radio for the source switch.

/**
 * The API returns keys masked, so every label built from a key has to be masked too. Mirrors
 * ProjectManagementService.MaskProviderKey: six characters or fewer have no middle to hide.
 */
export const maskKey = (key: string): string =>
  key.length <= 6 ? "*".repeat(key.length) : `${key.slice(0, 3)}***${key.slice(-3)}`;

/** The provider `fillProviderFormFlow` picks. Toasts name the provider, since the key is masked. */
const E2E_PROVIDER_NAME = "Keycloak";

const JWKS_URL = "https://www.googleapis.com/oauth2/v3/certs";

/** This run's entry: the list item, inside the Keycloak card, that names the masked key (#40 H4). */
const providerEntry = (page: Page, key: string): Locator =>
  providerCard(page, E2E_PROVIDER_NAME)
    .getByRole("listitem")
    .filter({ has: page.getByText(maskKey(key), { exact: true }) });

export async function navigateToExternalIdpFlow(page: Page) {
  await openSecretManagement(page, "external-idp", "External IdP");
}

/** The five catalogue cards, in the order #40 H1 fixes. */
const CARD_LABELS = [
  "Keycloak",
  "Okta",
  "Auth0",
  "Microsoft Entra ID (Azure AD)",
  "Others",
] as const;

/** The logo each catalogue card points at (#40 H16); Others has none and shows the fallback icon. */
const CARD_LOGOS: Record<string, RegExp | null> = {
  Keycloak: /\/assets\/images\/keycloak-icon-color\.svg$/,
  Okta: /\/assets\/images\/okta_symbol\.png$/,
  Auth0: /\/assets\/images\/auth0\.png$/,
  "Microsoft Entra ID (Azure AD)": /\/assets\/images\/azure\.png$/,
  Others: null,
};

const cardHeading = (page: Page, label: string): Locator =>
  page.getByRole("heading", { level: 3, name: label, exact: true });

/** The page-level button; the cards' "+" buttons are named "Add {label}" (#40 H2, H7). */
const pageAddProviderButton = (page: Page): Locator =>
  page.getByRole("button", { name: "Add provider", exact: true });

/**
 * One gallery card: the outermost element holding this card's heading and no other card's
 * heading. Scoping to the card keeps providers left by earlier runs under other types out of it.
 */
export function providerCard(page: Page, label: string): Locator {
  let card = page.locator("div").filter({ has: cardHeading(page, label) });
  for (const other of CARD_LABELS.filter((l) => l !== label)) {
    card = card.filter({ hasNot: cardHeading(page, other) });
  }
  return card.first();
}

/**
 * #40 H1, H12, C8: the gallery replaced the empty state. Every load shows the "Supported providers"
 * section with exactly the five cards in catalogue order and the page-level "Add provider"; a card
 * without entries carries a "Not configured" pill, and "No external IdP yet" is gone.
 */
export async function verifyEmptyStateFlow(page: Page) {
  const section = page
    .locator("section")
    .filter({ has: page.getByRole("heading", { name: "Supported providers", exact: true }) });
  // The gallery replaces its skeleton (#40 H13) once GetThirdPartyJwtProviders answers; on dev
  // that call took 0.6 s, 1.8 s and 15.0 s in three loads (probe-r1), so 15 s is not enough.
  await expect(section).toBeVisible({ timeout: 30000 });
  await expect(section.getByRole("heading", { level: 3 })).toHaveText([...CARD_LABELS]);
  await expect(pageAddProviderButton(page)).toBeVisible();
  await expect(page.getByText("No external IdP yet")).toHaveCount(0);

  // With no provider at all this is five "Not configured" pills; providers left by earlier runs
  // turn their card's pill into an "N configured" button instead.
  const configuredCards = await section.getByRole("button", { name: /^\d+ configured$/ }).count();
  await expect(section.getByText("Not configured", { exact: true })).toHaveCount(
    CARD_LABELS.length - configuredCards,
  );
}

/**
 * #40 H2, H16: every card tile but Others shows its catalogue logo, and the deployed asset URL
 * resolves (a broken image has naturalWidth 0). Others has no logo, only the fallback icon.
 */
export async function verifyLogosLoadedFlow(page: Page) {
  for (const label of CARD_LABELS) {
    const card = providerCard(page, label);
    await expect(card.getByRole("button", { name: `Add ${label}`, exact: true })).toBeVisible();
    const logo = CARD_LOGOS[label];
    if (!logo) {
      await expect(card.locator("img")).toHaveCount(0);
      continue;
    }
    // The tile comes first in the card; entry rows below it repeat the logo at 20 px.
    const tile = card.locator("img").first();
    await expect(tile).toHaveAttribute("src", logo);
    await expect
      .poll(() => tile.evaluate((img: HTMLImageElement) => (img.complete ? img.naturalWidth : 0)), {
        message: `${label} logo loaded`,
        timeout: 15000,
      })
      .toBeGreaterThan(0);
  }
}

/**
 * #40 H6, H7, C16: a card's "+" opens the add dialog with that type picked; closing it clears the
 * preset, so the page-level "Add provider" opens with nothing selected.
 */
export async function presetFromCardFlow(page: Page, label: string) {
  await page.getByRole("button", { name: `Add ${label}`, exact: true }).click();
  await expect(dialog(page).getByRole("heading", { name: "Add provider" })).toBeVisible({
    timeout: 15000,
  });
  await expect(dialog(page).getByRole("combobox", { name: "Provider" })).toContainText(label);
  await page.keyboard.press("Escape");
  await expect(dialog(page)).toBeHidden({ timeout: 10000 });

  await pageAddProviderButton(page).click();
  await expect(dialog(page).getByRole("heading", { name: "Add provider" })).toBeVisible({
    timeout: 15000,
  });
  await expect(dialog(page).getByRole("combobox", { name: "Provider" })).toContainText(
    "Select a provider",
  );
  await page.keyboard.press("Escape");
  await expect(dialog(page)).toBeHidden({ timeout: 10000 });
}

export async function openAddProviderDialogFlow(page: Page) {
  await pageAddProviderButton(page).click();
  await expect(dialog(page).getByRole("heading", { name: "Add provider" })).toBeVisible({
    timeout: 15000,
  });
}

export async function verifyRequiredFieldsRejectedFlow(page: Page) {
  const form = dialog(page);
  await form.getByRole("button", { name: "Add provider" }).click();

  await expect(form.getByText("Pick a provider")).toBeVisible({ timeout: 10000 });
  await expect(form.getByText(/Key is required/)).toBeVisible();
  // Issuer is optional (blank means "tokens without iss"), so an empty submit
  // explains that instead of rejecting it.
  await expect(form.getByText(/Issuer is required/)).toBeHidden();
  await expect(
    form.getByText(/Tokens carrying any issuer will not reach this provider/),
  ).toBeVisible();
}

async function selectOption(page: Page, triggerName: string, optionName: string) {
  await dialog(page).getByRole("combobox", { name: triggerName }).click();
  await page.getByRole("option", { name: optionName, exact: true }).click();
}

/** #40 H8: exactly the five catalogue options; Azure is offered under its Entra ID label. */
export async function verifyProvidersOfferedFlow(page: Page) {
  await dialog(page).getByRole("combobox", { name: "Provider" }).click();
  await expect(page.getByRole("option")).toHaveText([...CARD_LABELS]);
  for (const name of CARD_LABELS) {
    await expect(page.getByRole("option", { name, exact: true })).toBeVisible();
  }
  await expect(page.getByRole("option", { name: "Azure", exact: true })).toHaveCount(0);
  await page.keyboard.press("Escape");
}

/**
 * An HMAC algorithm stores a shared secret instead of fetching public keys, so the form must swap
 * the key source rather than show both — the backend rejects a provider carrying each one.
 */
/** Status reads as a labelled block rather than a bare switch, as it does on client credentials. */
export async function verifyStatusBlockFlow(page: Page) {
  const form = dialog(page);
  await expect(form.getByText("Status", { exact: true })).toBeVisible();
  await expect(form.getByText("Tokens from an inactive provider are not accepted.")).toBeVisible();
  await expect(form.getByRole("switch")).toBeVisible();
}

export async function verifyKeySourceFollowsAlgorithmFlow(page: Page) {
  const form = dialog(page);
  await expect(form.getByRole("textbox", { name: "JWKS URL" })).toBeVisible();

  await selectOption(page, "Signing algorithm", "HS256");
  await expect(form.getByLabel("Signing secret")).toBeVisible();
  await expect(form.getByRole("textbox", { name: "JWKS URL" })).toBeHidden();

  await selectOption(page, "Signing algorithm", "RS256");
  await expect(form.getByRole("textbox", { name: "JWKS URL" })).toBeVisible();
  await expect(form.getByLabel("Signing secret")).toBeHidden();
}

/**
 * The key source follows the algorithm family, not the provider brand.
 *
 * Both asymmetric sources are offered for every provider: brand is a leaky proxy for capability,
 * since a self-hosted Keycloak frequently has no JWKS this platform can reach. HMAC has no public
 * key to fetch at all, so it offers neither.
 */
export async function verifyKeySourceFollowsTheAlgorithmNotTheBrandFlow(page: Page) {
  const form = dialog(page);

  for (const provider of ["Keycloak", "Auth0", "Others"]) {
    await selectOption(page, "Provider", provider);
    await expect(form.getByRole("textbox", { name: "JWKS URL" })).toBeVisible();
    await expect(form.getByLabel("Upload certificate")).toBeVisible();
  }

  // HMAC verifies with the shared secret, so there is no certificate to choose.
  await selectOption(page, "Signing algorithm", "HS256");
  await expect(form.getByLabel("Upload certificate")).toBeHidden();
  await expect(form.getByLabel("Signing secret")).toBeVisible();

  await selectOption(page, "Signing algorithm", "RS256");
  await expect(form.getByLabel("Upload certificate")).toBeVisible();
}

/**
 * Issuer is optional, and leaving it blank is a deliberate configuration rather than an omission:
 * the provider then receives exactly the tokens that carry no `iss` claim.
 */
export async function verifyIssuerIsOptionalFlow(page: Page) {
  const form = dialog(page);

  await selectOption(page, "Provider", "Others");
  await form.getByLabel("Issuer").fill("");

  // Stated at the point of entry, because a blank issuer is easy to read as "matches anything"
  // when it means the opposite.
  await expect(
    form.getByText(/Tokens carrying any issuer will not reach this provider/),
  ).toBeVisible();

  // And saving is not blocked on it.
  await expect(form.getByText(/Issuer is required/)).toBeHidden();
}

/** Picking the certificate source replaces the JWKS field with a dropzone and an optional passphrase. */
export async function verifyCertificateUploadAndPassphraseFlow(page: Page) {
  const form = dialog(page);

  await selectOption(page, "Provider", "Others");
  await form.getByLabel("Upload certificate").click();

  await expect(form.getByRole("textbox", { name: "JWKS URL" })).toBeHidden();
  await expect(form.getByText("Click to upload or drag and drop")).toBeVisible();
  await expect(form.getByText(/\.crt, \.pem, \.der, \.pfx, \.p12/)).toBeVisible();

  // The certificate source always offers an optional passphrase field next to the dropzone.
  await expect(form.getByText("Passphrase (optional)")).toBeVisible();

  await form.locator('input[type="file"]').setInputFiles({
    name: "provider.pfx",
    mimeType: "application/x-pkcs12",
    buffer: Buffer.from("not-a-real-certificate"),
  });

  await expect(form.getByText("provider.pfx")).toBeVisible();
  await expect(form.getByLabel(/Passphrase/)).toBeVisible();

  // Masked by default, revealed by the toggle beside it.
  const passphrase = form.getByLabel(/Passphrase/);
  await expect(passphrase).toHaveAttribute("type", "password");
  await form.getByRole("button", { name: "Show passphrase" }).click();
  await expect(passphrase).toHaveAttribute("type", "text");

  // Back to the JWKS source, which drops the certificate fields again.
  await form.getByRole("radio", { name: "JWKS URL" }).click();
  await expect(form.getByText("Click to upload or drag and drop")).toBeHidden();
}

export async function fillProviderFormFlow(
  page: Page,
  provider: { key: string; issuer: string; audience: string },
) {
  const form = dialog(page);
  await selectOption(page, "Provider", E2E_PROVIDER_NAME);
  await form.getByLabel("Key").fill(provider.key);
  await form.getByLabel("Issuer").fill(provider.issuer);
  await form.getByLabel("Audiences").fill(provider.audience);
  await form.getByRole("textbox", { name: "JWKS URL" }).fill(JWKS_URL);
}

/** Claim mapping moved out of the create form: it is picked from a real token afterwards. */
export async function verifyFormAsksNothingAboutClaimsFlow(page: Page) {
  await expect(dialog(page).getByText("Claim mapping")).toBeHidden();
  await expect(dialog(page).getByLabel("User ID")).toBeHidden();
}

export async function saveNewProviderFlow(page: Page) {
  await dialog(page).getByRole("button", { name: "Add provider" }).click();
  await expect(page.getByText("Provider added", { exact: true })).toBeVisible({ timeout: 20000 });
  await expect(dialog(page)).toBeHidden({ timeout: 10000 });
}

/**
 * #40 H4, H9: the saved provider is listed inside the Keycloak card, as a list item named by its
 * masked key, with its issuer, audience and JWKS URL. The raw key is never rendered.
 */
export async function verifyProviderCardFlow(
  page: Page,
  provider: { key: string; issuer: string; audience: string },
) {
  const entry = providerEntry(page, provider.key);
  await expect(entry).toBeVisible({ timeout: 15000 });
  await expect(entry.getByText(provider.issuer, { exact: true })).toBeVisible();
  await expect(entry.getByText(provider.audience, { exact: true })).toBeVisible();
  await expect(entry.getByText(JWKS_URL, { exact: true })).toBeVisible();

  // The raw key is never rendered: the API only ever sends the mask.
  await expect(page.getByText(provider.key, { exact: true })).toHaveCount(0);
}

/**
 * #40 H5: a card with entries has an "N configured" pill that is a disclosure button; it starts
 * expanded, folds the list away and brings it back.
 */
export async function verifyCardCountAndCollapseFlow(page: Page, key: string) {
  const card = providerCard(page, E2E_PROVIDER_NAME);
  const pill = card.getByRole("button", { name: /^\d+ configured$/ });
  await expect(pill).toHaveAttribute("aria-expanded", "true");
  await expect(providerEntry(page, key)).toBeVisible();

  await pill.click();
  await expect(pill).toHaveAttribute("aria-expanded", "false");
  await expect(card.getByText(maskKey(key), { exact: true })).toBeHidden();

  await pill.click();
  await expect(pill).toHaveAttribute("aria-expanded", "true");
  await expect(providerEntry(page, key)).toBeVisible();
}

/**
 * Integration details live on the provider's own page now. It lists every header a caller sends,
 * and a lone provider never needs x-blocks-idp.
 */
export async function openDetailsAndVerifyIntegrationFlow(page: Page, key: string) {
  await page.getByRole("button", { name: `View details for ${maskKey(key)}` }).click();

  await expect(page.getByText("Calling the API with this provider's token")).toBeVisible({
    timeout: 15000,
  });
  await expect(page.getByText("Header optional")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Claim mapping" })).toBeVisible();

  await expect(page.getByRole("button", { name: "Copy x-blocks-key" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Copy x-blocks-idp" })).toBeVisible();
  await expect(page.getByText("Authorization", { exact: true })).toBeVisible();

  // The sample call is the IAM "me" endpoint, which is what proves a mapping end to end, and it
  // is copyable whole rather than one header at a time.
  const sample = page.getByText(/^curl .*\/iam\/me/);
  await expect(sample).toBeVisible();
  await expect(sample).toContainText(`${IDP_HEADER}: ${maskKey(key)}`);
  await expect(page.getByRole("button", { name: "Copy example request" })).toBeVisible();
}

/** #40 C15: "All providers" returns to the gallery, with the page-level "Add provider". */
export async function backToListFlow(page: Page) {
  await page.getByRole("button", { name: "All providers" }).click();
  await expect(pageAddProviderButton(page)).toBeVisible({ timeout: 15000 });
  await expect(
    page.getByRole("heading", { name: "Supported providers", exact: true }),
  ).toBeVisible();
}

export async function editProviderAndSaveFlow(page: Page, key: string, newIssuer: string) {
  await page.getByRole("button", { name: `Edit ${maskKey(key)}` }).click();
  await expect(dialog(page).getByRole("heading", { name: "Edit provider" })).toBeVisible();

  await dialog(page).getByLabel("Issuer").fill(newIssuer);
  await dialog(page).getByRole("button", { name: "Save changes" }).click();

  await expect(page.getByText("Provider updated", { exact: true })).toBeVisible({ timeout: 20000 });
  await expect(page.getByText(newIssuer)).toBeVisible({ timeout: 15000 });
}

export async function openEditProviderAndCloseFlow(page: Page, key: string) {
  await page.getByRole("button", { name: `Edit ${maskKey(key)}` }).click();
  await expect(dialog(page).getByRole("heading", { name: "Edit provider" })).toBeVisible();
  await dialog(page).getByRole("button", { name: "Cancel" }).click();
  await expect(dialog(page)).toBeHidden({ timeout: 10000 });
}

export async function deleteProviderFlow(page: Page, key: string) {
  await page.getByRole("button", { name: `Delete ${maskKey(key)}` }).click();
  await expect(
    page.getByText(`${E2E_PROVIDER_NAME} provider removed`, { exact: true }).first(),
  ).toBeVisible({ timeout: 20000 });
  await expect(page.getByRole("button", { name: `Delete ${maskKey(key)}` })).toBeHidden({
    timeout: 15000,
  });
}

const drawer = (page: Page): Locator =>
  page.getByRole("dialog").filter({ hasText: "Mapping table" });

export async function mapClaimsFromTokenFlow(page: Page, key: string, token: string) {
  await page.getByRole("button", { name: `Map JWT claim for ${maskKey(key)}` }).click();

  const panel = drawer(page);
  await expect(panel.getByText("Mapping table")).toBeVisible({ timeout: 15000 });

  // The table opens on the default claim per field; decoding a token lists the other claims.
  await expect(panel.getByRole("combobox", { name: "User ID" })).toBeVisible();

  await panel.getByLabel("JSON Web Token (JWT)").fill(token);
  await panel.getByRole("button", { name: "Decode" }).click();

  await expect(panel.getByRole("status")).toContainText("Decoded successfully", {
    timeout: 10000,
  });

  await panel.getByRole("combobox", { name: "Username" }).click();
  await page.getByRole("option", { name: "preferred_username", exact: true }).click();

  await panel.getByRole("button", { name: "Save" }).click();
  await expect(
    page.getByText(`Claim mapping saved for ${E2E_PROVIDER_NAME}`, { exact: true }),
  ).toBeVisible({
    timeout: 20000,
  });
}

export async function verifyUnreadableTokenRejectedFlow(page: Page, key: string) {
  await page.getByRole("button", { name: `Map JWT claim for ${maskKey(key)}` }).click();

  const panel = drawer(page);
  await panel.getByLabel("JSON Web Token (JWT)").fill("not-a-jwt");
  await panel.getByRole("button", { name: "Decode" }).click();
  await expect(panel.getByRole("status")).toContainText("not a readable JWT", { timeout: 10000 });

  await panel.getByRole("button", { name: "Cancel" }).click();
  await expect(panel).toBeHidden({ timeout: 10000 });
}

/** The key field behaves like the signing secret: empty, with the stored value only as a hint. */
export async function verifyEditFormLeavesTheKeyBlankFlow(page: Page, key: string) {
  await page.getByRole("button", { name: `Edit ${maskKey(key)}` }).click();
  await expect(dialog(page).getByRole("heading", { name: "Edit provider" })).toBeVisible();

  const field = dialog(page).getByLabel("Key");
  await expect(field).toHaveValue("");
  await expect(field).toHaveAttribute("placeholder", new RegExp(`leave blank to keep`));
  await expect(
    dialog(page).getByText("Leave this blank to keep it", { exact: false }),
  ).toBeVisible();

  // Saving without touching it must not clear or rename the key.
  await dialog(page).getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByText("Provider updated", { exact: true })).toBeVisible({ timeout: 20000 });
  await expect(page.getByText(maskKey(key), { exact: true }).first()).toBeVisible();
}

/**
 * Enabling and disabling happens from the row itself, and is confirmed first: it stops every token
 * from the provider being accepted, while keeping the configuration.
 */
export async function toggleProviderFromListFlow(page: Page, key: string) {
  const masked = maskKey(key);

  await page.getByRole("button", { name: `Disable ${masked}` }).click();
  await expect(page.getByRole("heading", { name: "Disable provider" })).toBeVisible({
    timeout: 15000,
  });
  await page.getByRole("button", { name: "Disable", exact: true }).click();
  await expect(
    page.getByText(`${E2E_PROVIDER_NAME} provider disabled`, { exact: true }),
  ).toBeVisible({ timeout: 20000 });
  await expect(page.getByText("Inactive")).toBeVisible({ timeout: 15000 });

  await page.getByRole("button", { name: `Enable ${masked}` }).click();
  await expect(page.getByRole("heading", { name: "Enable provider" })).toBeVisible();
  await page.getByRole("button", { name: "Enable", exact: true }).click();
  await expect(
    page.getByText(`${E2E_PROVIDER_NAME} provider enabled`, { exact: true }),
  ).toBeVisible({ timeout: 20000 });
}

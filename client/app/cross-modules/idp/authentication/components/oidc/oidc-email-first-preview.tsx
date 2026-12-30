import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  SOCIAL_AUTH_PROVIDERS_CONFIG,
  SSO_PROVIDERS,
} from "@blocks-idp/authentication/constants/sso-providers.constant";
import {
  OidcPreviewShell,
  PreviewButton,
  PreviewField,
  PreviewHeading,
  type OidcPagePreviewProps,
} from "./oidc-preview-shared";

/** The "{provider}" placeholder, replaced as plain text (never parsed as markup). */
const withProvider = (text: string, provider: string) => text.replaceAll("{provider}", provider);

const PreviewStep = ({ caption, children }: { caption: string; children: ReactNode }) => (
  <section
    className="border-b border-(--border) pb-5 last:border-b-0 last:pb-0"
    aria-label={caption}
  >
    <p className="mb-3 text-xs text-(--muted)">{caption}</p>
    {children}
  </section>
);

/**
 * The IAM login page's email step (story #409) in its four states, stacked in one shell:
 * the email step, several matches, one match and no match with password sign-in off.
 */
export const OidcEmailFirstPreview = (props: OidcPagePreviewProps) => {
  const { t } = useT("os.idp.oidc");
  const copy = props.template.pages.emailFirst;
  const login = props.template.pages.login;
  const microsoft = SOCIAL_AUTH_PROVIDERS_CONFIG[SSO_PROVIDERS.microsoft];
  const sampleOne = t("OIDC_EMAIL_FIRST_PREVIEW.SAMPLE_ENTRY_ONE");
  const entries = [sampleOne, t("OIDC_EMAIL_FIRST_PREVIEW.SAMPLE_ENTRY_TWO")];
  return (
    <OidcPreviewShell {...props} pageLabel={t("OIDC_EMAIL_FIRST_PREVIEW.PAGE_LABEL")}>
      <div className="flex flex-col gap-5">
        <PreviewStep caption={t("OIDC_EMAIL_FIRST_PREVIEW.STEP_EMAIL")}>
          <PreviewHeading>{copy.heading}</PreviewHeading>
          <PreviewField label={copy.emailLabel} />
          <PreviewButton>{copy.continueButton}</PreviewButton>
          <p className="mt-3 text-xs text-(--muted) sm:mt-4">
            {login.signupPrompt} <span className="oidc-sci-fi-link">{login.signupLink}</span>
          </p>
        </PreviewStep>
        <PreviewStep caption={t("OIDC_EMAIL_FIRST_PREVIEW.STEP_CHOICE")}>
          <PreviewHeading>{copy.providerChoiceHeading}</PreviewHeading>
          <div className="space-y-3">
            {entries.map((entry) => (
              <div
                key={entry}
                className="flex items-center gap-3 rounded-lg border border-(--border) bg-(--accent-soft) p-4 text-sm text-(--fg)"
              >
                {microsoft?.imageSrc && (
                  <img
                    src={microsoft.imageSrc}
                    alt=""
                    aria-hidden
                    className="h-5 w-5 object-contain"
                  />
                )}
                <span>{entry}</span>
              </div>
            ))}
          </div>
          <div className="mt-3 flex flex-wrap gap-2 text-xs">
            <span className="oidc-sci-fi-link">{copy.signInAnotherWayLink}</span>
            <span className="text-(--muted)">·</span>
            <span className="oidc-sci-fi-link">{copy.useDifferentEmailLink}</span>
          </div>
        </PreviewStep>
        <PreviewStep caption={t("OIDC_EMAIL_FIRST_PREVIEW.STEP_REDIRECT")}>
          <p className="text-sm text-(--fg)">{withProvider(copy.redirectingMessage, sampleOne)}</p>
        </PreviewStep>
        <PreviewStep caption={t("OIDC_EMAIL_FIRST_PREVIEW.STEP_NO_MATCH")}>
          <p className="text-sm text-(--muted)">{copy.noMatchMessage}</p>
        </PreviewStep>
      </div>
    </OidcPreviewShell>
  );
};

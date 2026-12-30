import { z } from "zod";
import { tStatic } from "@seliseblocks/genesis-os";
import type { IMigrationAreaSelection } from "@blocks-identifier/models/project.model";
import { navText } from "@/constants/nav-text";
import { SHARED_MODULE as LOGIC_SHARED_MODULE } from "@/modules/logic/i18n/shared";

const I18N_MODULE = "os.environments";
const LOCALIZATION_SHARED_MODULE = "localization.shared";

const text = (key: string) => tStatic(I18N_MODULE, key);
const logicText = (key: string) => tStatic(LOGIC_SHARED_MODULE, key);
const localizationText = (key: string) => tStatic(LOCALIZATION_SHARED_MODULE, key);

export type MigrationAreaItem = {
  area: string;
  /** Read at render, so a language change shows up. Uses the side menu's text where it has one. */
  label: () => string;
};

export type MigrationAreaGroup = {
  id: string;
  label: () => string;
  /** Whether the group offers the "Copy secrets" switch. */
  hasCopySecrets: boolean;
  items: MigrationAreaItem[];
};

/** The features the wizard can migrate, grouped and ordered like the console's side menu. */
export const MIGRATION_AREA_GROUPS: MigrationAreaGroup[] = [
  {
    id: "secrets-configs",
    label: () => navText("NAVIGATION_MENUS.SECRETS_CONFIGS"),
    hasCopySecrets: true,
    items: [
      { area: "notification-config", label: () => navText("NAVIGATION_MENUS.NOTIFICATION") },
      { area: "push-settings", label: () => text("MIGRATION_AREAS.PUSH") },
      { area: "actions", label: () => navText("NAVIGATION_MENUS.ACTIONS") },
      { area: "webhooks", label: () => navText("NAVIGATION_MENUS.WEBHOOKS") },
      { area: "captcha", label: () => navText("NAVIGATION_MENUS.CAPTCHA") },
      { area: "mfa", label: () => navText("NAVIGATION_MENUS.MFA") },
    ],
  },
  {
    id: "identity-access",
    label: () => navText("NAVIGATION_MENUS.IDENTITY_ACCESS"),
    hasCopySecrets: false,
    items: [
      { area: "iam", label: () => text("MIGRATION_AREAS.ROLES_PERMISSIONS") },
      { area: "platform-data-access", label: () => navText("NAVIGATION_MENUS.DATA_ACCESS") },
      { area: "api-endpoint-settings", label: () => navText("NAVIGATION_MENUS.API_SETTINGS") },
      { area: "authentication", label: () => text("MIGRATION_FORM_SCHEMA.AUTHENTICATION") },
    ],
  },
  {
    id: "data",
    label: () => navText("NAVIGATION_MENUS.DATA"),
    hasCopySecrets: true,
    items: [
      { area: "schemas", label: () => text("MIGRATION_AREAS.SCHEMAS") },
      { area: "storage-config", label: () => navText("NAVIGATION_MENUS.STORAGE") },
    ],
  },
  {
    id: "logic",
    label: () => logicText("NAVIGATION_MENUS.LOGIC"),
    hasCopySecrets: false,
    items: [
      { area: "workflow", label: () => logicText("NAVIGATION_MENUS.WORKFLOW") },
      { area: "scheduler", label: () => logicText("NAVIGATION_MENUS.SCHEDULES") },
      { area: "functions", label: () => logicText("NAVIGATION_MENUS.FUNCTIONS") },
      { area: "proxies", label: () => logicText("NAVIGATION_MENUS.PROXY") },
    ],
  },
  {
    id: "localization",
    label: () => localizationText("NAVIGATION.LOCALIZATION"),
    hasCopySecrets: false,
    items: [
      { area: "localization", label: () => text("MIGRATION_AREAS.LANGUAGES_MODULES") },
      { area: "localization-keys", label: () => text("MIGRATION_AREAS.KEYS") },
      { area: "glossary", label: () => localizationText("NAVIGATION.GLOSSARY") },
    ],
  },
  {
    id: "email-management",
    label: () => navText("NAVIGATION_MENUS.EMAIL_MANAGEMENT"),
    hasCopySecrets: false,
    items: [{ area: "mail-template", label: () => text("MIGRATION_AREAS.MAIL_TEMPLATES") }],
  },
];

/** The label of an area, or the area name when the wizard does not know it. */
export const getMigrationAreaLabel = (area: string): string => {
  for (const group of MIGRATION_AREA_GROUPS) {
    const item = group.items.find((i) => i.area === area);
    if (item) return item.label();
  }
  return area;
};

export type MigrationGroupSelection = {
  id: string;
  /** The selected area names of the group. */
  areas: string[];
  updateExisting: boolean;
  copySecrets: boolean;
};

export const getEnvironmentServiceSelectionFormDefaultValue = () => ({
  sourceEnvironment: "",
  sourceEnvironmentName: "",
  targetEnvironment: "",
  targetEnvironmentName: "",
  groups: MIGRATION_AREA_GROUPS.map((group): MigrationGroupSelection => ({
    id: group.id,
    areas: [],
    updateExisting: false,
    copySecrets: false,
  })),
});

export const reviewConfirmFormDefaultValue = {
  confirmed: false,
};

/** The selected areas in menu order, each with its group's switches. */
export const buildMigrationAreas = (groups: MigrationGroupSelection[]): IMigrationAreaSelection[] =>
  MIGRATION_AREA_GROUPS.flatMap((group) => {
    const selection = groups.find((g) => g.id === group.id);
    if (!selection) return [];
    return group.items
      .filter((item) => selection.areas.includes(item.area))
      .map((item) => ({
        area: item.area,
        updateExisting: selection.updateExisting,
        copySecrets: group.hasCopySecrets && selection.copySecrets,
      }));
  });

export const createEnvironmentServiceSelectionFormSchema = () =>
  z.object({
    sourceEnvironment: z
      .string()
      .min(1, tStatic(I18N_MODULE, "MIGRATION_FORM_SCHEMA.SOURCE_ENVIRONMENT_IS_REQUIRED")),
    sourceEnvironmentName: z.string(),
    targetEnvironment: z
      .string()
      .min(1, tStatic(I18N_MODULE, "MIGRATION_FORM_SCHEMA.TARGET_ENVIRONMENT_IS_REQUIRED")),
    targetEnvironmentName: z.string(),
    groups: z
      .array(
        z.object({
          id: z.string(),
          areas: z.array(z.string()),
          updateExisting: z.boolean(),
          copySecrets: z.boolean(),
        }),
      )
      .refine((groups) => groups.some((group) => group.areas.length > 0), {
        message: tStatic(I18N_MODULE, "MIGRATION_FORM_SCHEMA.AT_LEAST_ONE_SERVICE_MUST"),
      }),
  });

export const createMigrationVerificationSchema = () =>
  z.object({
    verificationCode: z
      .string()
      .min(5, tStatic(I18N_MODULE, "MIGRATION_FORM_SCHEMA.VERIFICATION_CODE_MUST_BE_5"))
      .max(5, tStatic(I18N_MODULE, "MIGRATION_FORM_SCHEMA.VERIFICATION_CODE_MUST_BE_5")),
  });

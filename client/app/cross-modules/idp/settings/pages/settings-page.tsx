import { PageHeader } from "@/components/page-header/page-header";
import { useT } from "@seliseblocks/genesis-os";
import { useQueryState } from "nuqs";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { SETTINGS_TAB_META } from "@blocks-idp/settings/constants/settings-tab-meta";
import type { SettingsTabValue } from "@blocks-idp/settings/models/settings.model";
import {
  SettingsTabActionsProvider,
  SettingsTabActionsSlot,
} from "@blocks-idp/settings/components/settings-tab-actions";
import { AuthConfigTab } from "@blocks-idp/settings/pages/tabs/auth-config-tab";
import { IamConfigTab } from "@blocks-idp/settings/pages/tabs/iam-config-tab";
import { OrganizationConfigTab } from "@blocks-idp/settings/pages/tabs/organization-config-tab";
import { SignupSettingsTab } from "@blocks-idp/settings/pages/tabs/signup-settings-tab";

const SETTINGS_TABS: { value: SettingsTabValue; labelKey: string }[] = [
  { value: "auth-config", labelKey: "SETTINGS_PAGE.TAB_AUTH" },
  { value: "iam-config", labelKey: "SETTINGS_PAGE.TAB_IAM" },
  { value: "signup-settings", labelKey: "SETTINGS_PAGE.TAB_SIGNUP" },
  { value: "organization-config", labelKey: "SETTINGS_PAGE.TAB_ORGANIZATION" },
];

const DEFAULT_SETTINGS_TAB: SettingsTabValue = "auth-config";

const isSettingsTabValue = (value: string | null): value is SettingsTabValue =>
  SETTINGS_TABS.some((tab) => tab.value === value);

export const IdpSettingsPage = () => {
  const { t } = useT("os.idp.settings");
  const [settingsTab, setSettingsTab] = useQueryState("settingsTab", {
    defaultValue: DEFAULT_SETTINGS_TAB,
  });

  const activeTab: SettingsTabValue = isSettingsTabValue(settingsTab)
    ? settingsTab
    : DEFAULT_SETTINGS_TAB;

  const handleTabChange = (value: string) => {
    void setSettingsTab(value);
  };

  const activeTabMeta = SETTINGS_TAB_META[activeTab];

  return (
    <SettingsTabActionsProvider>
      <Tabs value={activeTab} onValueChange={handleTabChange} className="flex w-full flex-col">
        <PageHeader
          title={t(activeTabMeta.titleKey)}
          description={t(activeTabMeta.descriptionKey)}
        />

        <div className="mb-4 flex flex-col gap-3 sm:mb-5 sm:flex-row sm:flex-wrap sm:items-center sm:justify-between sm:gap-x-4 sm:gap-y-3">
          <div className="flex min-w-0 items-center gap-4">
            <div className="md:hidden">
              <Select value={activeTab} onValueChange={handleTabChange}>
                <SelectTrigger className="w-56" aria-label={t("SETTINGS_PAGE.SECTION_LABEL")}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {SETTINGS_TABS.map((tab) => (
                    <SelectItem key={tab.value} value={tab.value}>
                      {t(tab.labelKey)}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
            <div className="hidden items-center md:flex">
              {/* Blocks One's tabs: underline, not a segmented pill. The active tab is the
                  primary colour with a 2px underline on the row's hairline. */}
              <TabsList className="h-9 gap-5 rounded-none border-b border-border bg-transparent p-0 text-muted-foreground">
                {SETTINGS_TABS.map((tab) => (
                  <TabsTrigger
                    key={tab.value}
                    value={tab.value}
                    className="h-full rounded-none border-b-2 border-transparent px-1 py-0 text-sm font-medium text-muted-foreground shadow-none hover:text-high-emphasis focus-visible:ring-inset data-[state=active]:border-primary data-[state=active]:bg-transparent data-[state=active]:text-primary data-[state=active]:shadow-none"
                  >
                    {t(tab.labelKey)}
                  </TabsTrigger>
                ))}
              </TabsList>
            </div>
          </div>
          <SettingsTabActionsSlot activeTab={activeTab} />
        </div>

        <TabsContent value="auth-config">
          <AuthConfigTab />
        </TabsContent>
        <TabsContent value="iam-config">
          <IamConfigTab />
        </TabsContent>
        <TabsContent value="signup-settings">
          <SignupSettingsTab />
        </TabsContent>
        <TabsContent value="organization-config">
          <OrganizationConfigTab />
        </TabsContent>
      </Tabs>
    </SettingsTabActionsProvider>
  );
};

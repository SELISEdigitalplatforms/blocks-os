import { useT } from "@seliseblocks/genesis-os";
import { Tabs, TabsContent, TabsList, TabsTrigger, underlineTabTriggerClass, underlineTabsListClass } from "@/components/ui-kits/tabs/tabs";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { AuthTab } from "@/modules/logic/function-app/pages/playground-page/request/auth-tab";
import { BodyTab } from "@/modules/logic/function-app/pages/playground-page/request/body-tab";
import { HeadersTab } from "@/modules/logic/function-app/pages/playground-page/request/headers-tab";
import { ParamsTab } from "@/modules/logic/function-app/pages/playground-page/request/params-tab";
import { SettingsTab } from "@/modules/logic/function-app/pages/playground-page/request/settings-tab";
import { TestsTab } from "@/modules/logic/function-app/pages/playground-page/request/tests-tab";
import { VariablesTab } from "@/modules/logic/function-app/pages/playground-page/request/variables-tab";
import { variableUsage } from "@/modules/logic/function-app/utils/playground/build-call";
import { activeRows, hasBody, routeParams, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import type { IPlaygroundVariable } from "@/modules/logic/function-app/utils/playground/variables";

export type BuilderTab = "params" | "headers" | "body" | "auth" | "variables" | "tests" | "settings";

interface IRequestBuilderProps {
  draft: IRequestDraft;
  schema: unknown;
  tab: BuilderTab;
  onTab: (tab: BuilderTab) => void;
  onChange: (patch: Partial<IRequestDraft>) => void;
  variables: IPlaygroundVariable[];
  onVariables: (variables: IPlaygroundVariable[]) => void;
  missing: string[];
  tenantKey: string;
  values: ReadonlyMap<string, string>;
}

const Count = ({ value }: Readonly<{ value: number }>) => (value > 0 ? <span className="ml-1 text-[11px] text-low-emphasis">{value}</span> : null);

/** The HTTP request tabs: Params, Headers, Body, Auth, Variables, Tests, Settings. */
export const RequestBuilder = ({ draft, schema, tab, onTab, onChange, variables, onVariables, missing, tenantKey, values }: Readonly<IRequestBuilderProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const bodySet = hasBody(draft.method) && draft.bodyMode !== "none";
  return (
    <Tabs value={tab} onValueChange={(value) => onTab(value as BuilderTab)} className="flex flex-col gap-3">
      <TabsList className={cn(underlineTabsListClass, "overflow-x-auto overflow-y-hidden")}>
        <TabsTrigger value="params" className={underlineTabTriggerClass}>
          <span>{t("PG.PARAMS")}</span>
          <Count value={activeRows(draft.params).length + routeParams(draft.path).length} />
        </TabsTrigger>
        <TabsTrigger value="headers" className={underlineTabTriggerClass}>
          <span>{t("PG.HEADERS")}</span>
          <Count value={activeRows(draft.headers).length} />
        </TabsTrigger>
        <TabsTrigger value="body" className={underlineTabTriggerClass}>
          <span>{t("PG.BODY")}</span>
          {bodySet && <span className="ml-1 h-1.5 w-1.5 rounded-full bg-primary" aria-hidden="true" />}
        </TabsTrigger>
        <TabsTrigger value="auth" className={underlineTabTriggerClass}>
          {t("PG.AUTH")}
        </TabsTrigger>
        <TabsTrigger value="variables" className={underlineTabTriggerClass}>
          <span>{t("PG.VARIABLES")}</span>
          {missing.length > 0 && <span className="ml-1 h-1.5 w-1.5 rounded-full bg-warning-500" aria-hidden="true" />}
        </TabsTrigger>
        <TabsTrigger value="tests" className={underlineTabTriggerClass}>
          <span>{t("PG.TESTS")}</span>
          <Count value={draft.tests.length} />
        </TabsTrigger>
        <TabsTrigger value="settings" className={underlineTabTriggerClass}>
          {t("PG.SETTINGS")}
        </TabsTrigger>
      </TabsList>
      <TabsContent value="params">
        <ParamsTab draft={draft} onChange={onChange} />
      </TabsContent>
      <TabsContent value="headers">
        <HeadersTab draft={draft} onChange={onChange} />
      </TabsContent>
      <TabsContent value="body">
        <BodyTab draft={draft} schema={schema} onChange={onChange} />
      </TabsContent>
      <TabsContent value="auth">
        <AuthTab draft={draft} onChange={onChange} tenantKey={tenantKey} values={values} />
      </TabsContent>
      <TabsContent value="variables">
        <VariablesTab variables={variables} onChange={onVariables} missing={missing} usage={variableUsage(draft)} />
      </TabsContent>
      <TabsContent value="tests">
        <TestsTab tests={draft.tests} onChange={(tests) => onChange({ tests })} />
      </TabsContent>
      <TabsContent value="settings">
        <SettingsTab settings={draft.settings} onChange={(settings) => onChange({ settings })} />
      </TabsContent>
    </Tabs>
  );
};

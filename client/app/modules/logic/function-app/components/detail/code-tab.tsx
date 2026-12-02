import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Card } from "@/components/ui-kits/card/card";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { BlocksApisPanel, EnvironmentPanel } from "@/modules/logic/function-app/components/detail/env-panels";
import { GuidePanel } from "@/modules/logic/function-app/components/detail/guide-panel";
import { missingPackages, PackagesPanel, useAddLatestPackage } from "@/modules/logic/function-app/components/detail/packages-panel";
import { FindingsList } from "@/modules/logic/function-app/components/files-tab/file-panel";
import { WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import type { ICheckFinding } from "@/modules/logic/function-app/types/function-app.types";
import type { IEnvUse } from "@/modules/logic/function-app/utils/code-scan";
import type { ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";
import { withCode } from "@/modules/logic/function-app/utils/rich";

export const SIDE_PANELS = ["environment", "packages", "apis", "guide"] as const;
export type SidePanel = (typeof SIDE_PANELS)[number];

const SIDE_KEYS: Record<SidePanel, string> = {
  environment: "DETAIL.SIDE_ENVIRONMENT",
  packages: "DETAIL.SIDE_PACKAGES",
  apis: "DETAIL.SIDE_APIS",
  guide: "DETAIL.SIDE_GUIDE",
};

const EDITOR_HEIGHT = "max(400px, calc(100dvh - 300px))";

interface ICodeTabProps {
  path: string;
  code: string;
  onCodeChange: (code: string) => void;
  mark: Mark | null;
  findings: ICheckFinding[];
  side: SidePanel;
  onSideChange: (side: SidePanel) => void;
  uses: IEnvUse[];
  maxPods: number | null;
}

/** Code: the function's file in the editor, and beside it Environment, Packages, Blocks APIs and Guide. */
export const CodeTab = ({ path, code, onCodeChange, mark, findings, side, onSideChange, uses, maxPods }: ICodeTabProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const packages = useAddLatestPackage();
  const missing = missingPackages(code, packages.packages);
  const fileName = path.split("/").at(-1) ?? path;

  return (
    <div className="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_400px]">
      <div className="flex min-w-0 flex-col gap-3">
        <Card className="flex min-w-0 flex-col overflow-hidden" style={{ height: EDITOR_HEIGHT }}>
          <div className="flex shrink-0 items-center justify-between gap-3 border-b bg-surface-app pr-4">
            <span className="flex items-center gap-1.5 border-b-2 border-primary px-4 py-2.5 font-mono text-xs font-semibold text-primary">
              {fileName}
              {mark && <ChangeMark mark={mark} />}
            </span>
            <span className="text-xs text-low-emphasis">{t("FILES.EDITOR_FOOTER", { language: "TypeScript", lines: code.split("\n").length })}</span>
          </div>
          <div className="min-h-0 flex-1">
            <WorkspaceEditor
              path={path}
              language="typescript"
              value={code}
              onChange={onCodeChange}
              ariaLabel={path}
              packages={{
                missing,
                onAdd: (name) => packages.addLatest(name),
                message: (name) => t("PACKAGES.NOT_INSTALLED", { name }),
                action: (name) => t("PACKAGES.ADD_NAMED", { name }),
              }}
            />
          </div>
          {missing.map((name) => (
            <div key={name} className="flex shrink-0 items-center gap-2 border-t bg-warning-50 px-4 py-2 text-xs text-warning-800">
              <span>{withCode(t("PACKAGES.NOT_INSTALLED_LINE", { name }))}</span>
              <button
                type="button"
                className="font-semibold text-primary hover:underline disabled:opacity-50"
                disabled={packages.adding !== null || packages.isSaving}
                onClick={() => packages.addLatest(name)}
              >
                {t("PACKAGES.ADD_PACKAGE")}
              </button>
            </div>
          ))}
          <p className="shrink-0 border-t bg-surface-app px-4 py-2.5 text-xs text-medium-emphasis">
            {withCode(t("DETAIL.CODE_NOTE"))}{" "}
            <Link to={scoped(FUNCTION_APP_ROUTES.PACKAGES)} className="font-semibold text-primary hover:underline">
              {t("DETAIL.PACKAGES_LINK")}
            </Link>
          </p>
        </Card>
        <FindingsList findings={findings} />
      </div>

      <Tabs value={side} onValueChange={(value) => onSideChange(value as SidePanel)} className="flex min-w-0 flex-col gap-3">
        <TabsList className="grid h-[42px] w-full shrink-0 grid-cols-4 bg-blocks-primary-shades-300">
          {SIDE_PANELS.map((panel) => (
            <TabsTrigger key={panel} value={panel} className="h-8 min-w-0 px-2 text-sm font-medium">
              {t(SIDE_KEYS[panel])}
            </TabsTrigger>
          ))}
        </TabsList>
        <TabsContent value="environment" className="mt-0 flex flex-col gap-3">
          <EnvironmentPanel uses={uses} packageCount={Object.keys(packages.packages).length} maxPods={maxPods} />
        </TabsContent>
        <TabsContent value="packages" className="mt-0">
          <PackagesPanel code={code} list={packages} />
        </TabsContent>
        <TabsContent value="apis" className="mt-0">
          <BlocksApisPanel />
        </TabsContent>
        <TabsContent value="guide" className="mt-0">
          <GuidePanel />
        </TabsContent>
      </Tabs>
    </div>
  );
};

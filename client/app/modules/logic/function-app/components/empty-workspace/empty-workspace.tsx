import { BookOpen, FileInput, Plus, Sparkles, type LucideIcon } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { FunctionIcon } from "@/modules/logic/components/nav-icons";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { runCommand, useHasCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";

const STEPS = ["WORKBENCH.EMPTY_STEP_1", "WORKBENCH.EMPTY_STEP_2", "WORKBENCH.EMPTY_STEP_3", "WORKBENCH.EMPTY_STEP_4"];

interface ILinkCardProps {
  command: string;
  icon: LucideIcon;
  titleKey: string;
  textKey: string;
}

/** A link card that runs a command; hidden until a feature registers that command. */
const LinkCard = ({ command, icon: Icon, titleKey, textKey }: Readonly<ILinkCardProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const available = useHasCommand(command);
  if (!available) return null;
  return (
    <button
      type="button"
      className="flex w-60 items-start gap-3 rounded-md border bg-card px-4 py-3 text-left hover:border-primary/50 hover:bg-primary/5"
      onClick={() => runCommand(command)}
    >
      <Icon className="mt-0.5 h-5 w-5 shrink-0 text-primary" />
      <span className="flex flex-col">
        <span className="text-sm font-semibold text-high-emphasis">{t(titleKey)}</span>
        <span className="text-xs text-medium-emphasis">{t(textKey)}</span>
      </span>
    </button>
  );
};

/** First visit, no functions yet (OS look, outside the workbench): create one, import, or learn how. */
export const EmptyWorkspace = ({ onNewFunction }: Readonly<{ onNewFunction: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card className="flex min-h-0 flex-1 flex-col items-center overflow-auto px-6 py-14 text-center">
      <div className="flex h-14 w-14 items-center justify-center rounded-full bg-primary/10 text-primary">
        <FunctionIcon className="h-7 w-7" />
      </div>
      <h2 className="mt-5 text-lg font-medium text-high-emphasis">{t("WORKBENCH.EMPTY_TITLE")}</h2>
      <p className="mt-1 max-w-md text-sm text-medium-emphasis">{t("WORKBENCH.EMPTY_TEXT")}</p>
      <div className="mt-6 flex gap-2">
        <Button className="gap-1.5" onClick={onNewFunction}>
          <Plus className="h-4 w-4" />
          <span>{t("HEADER.NEW_FUNCTION")}</span>
        </Button>
        <Button variant="outline" className="gap-1.5" onClick={() => runCommand(WORKBENCH_COMMANDS.IMPORT)}>
          <FileInput className="h-4 w-4" />
          <span>{t("HEADER.MIGRATE")}</span>
        </Button>
      </div>
      <div className="mt-6 flex flex-wrap justify-center gap-3">
        <LinkCard command={WORKBENCH_COMMANDS.GET_STARTED} icon={BookOpen} titleKey="WORKBENCH.GET_STARTED" textKey="WORKBENCH.GET_STARTED_TEXT" />
        <LinkCard command={WORKBENCH_COMMANDS.BROWSE_EXAMPLES} icon={Sparkles} titleKey="WORKBENCH.BROWSE_EXAMPLES" textKey="WORKBENCH.BROWSE_EXAMPLES_TEXT" />
      </div>
      <ol className="mt-8 flex flex-col gap-3 text-left text-sm text-high-emphasis">
        {STEPS.map((key, index) => (
          <li key={key} className="flex items-center gap-3">
            <span className="flex h-6 w-6 items-center justify-center rounded-full bg-primary/10 text-xs font-semibold text-primary">{index + 1}</span>
            <span>{t(key)}</span>
          </li>
        ))}
      </ol>
    </Card>
  );
};

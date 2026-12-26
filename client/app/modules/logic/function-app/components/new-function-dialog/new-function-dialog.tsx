import { useState } from "react";
import { Zap } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import {
  FUNCTION_TEMPLATES,
  type FunctionTemplateId,
} from "@/modules/logic/function-app/constants/templates";
import { ChoiceCards } from "@/modules/logic/function-app/components/choice-cards/choice-cards";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { useSaveFiles, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { newFunctionSettings } from "@/modules/logic/function-app/utils/new-function-settings";
import { useSystemOnlyReason } from "@blocks-idp/iam/hooks/use-grant-scope";
import {
  functionFile,
  functionIds,
  functionSettingsFile,
} from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";
import { useCan } from "@/lib/feature-access/feature-access-context";

interface INewFunctionDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onCreated: (functionId: string) => void;
}

/** The code of a new function: the description (if any) as a comment, then the starter. */
export const newFunctionCode = (templateId: FunctionTemplateId, description: string) => {
  const template =
    FUNCTION_TEMPLATES.find((item) => item.id === templateId) ?? FUNCTION_TEMPLATES[0];
  const lines = description
    .trim()
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean);
  const comment = lines.map((line) => "// " + line).join("\n");
  const header = lines.length ? comment + "\n\n" : "";
  return `${header}${template.code}`;
};

/** "Create function": a starter becomes `functions/<id>.ts` (marked A until commit) plus its settings file. */
export const NewFunctionDialog = ({ open, onOpenChange, onCreated }: INewFunctionDialogProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const saveFiles = useSaveFiles();
  // A function's permission is created through the permissions' API: `permissions::manage` too (SPEC37 Appendix B).
  const canManagePermissions = useCan()("permissions", "manage");
  const canCreatePermission = useSystemOnlyReason() === undefined && canManagePermissions;
  const [name, setName] = useState("");
  const [templateId, setTemplateId] = useState<FunctionTemplateId>("minimal");
  const [description, setDescription] = useState("");
  const [touched, setTouched] = useState(false);

  const rules = useFnRules();
  const id = name.trim();
  // A reserved name (`manage`) reads as taken: the platform uses it.
  const taken = functionIds(workspace).includes(id) || rules.reservedNames.includes(id);
  let problem: string | null = null;
  if (!new RegExp(rules.functionId.pattern).test(id)) problem = t("NEW_FUNCTION.NAME_RULE");
  else if (taken) problem = t("NEW_FUNCTION.NAME_TAKEN");

  const close = (next: boolean) => {
    if (!next) {
      setName("");
      setDescription("");
      setTemplateId("minimal");
      setTouched(false);
    }
    onOpenChange(next);
  };

  const create = async () => {
    setTouched(true);
    if (problem || !workspace) return;
    try {
      const { settings, noRights } = await newFunctionSettings(id, canCreatePermission);
      await saveFiles.mutateAsync({
        expectedVersion: workspace.version,
        files: [
          { path: functionFile(id), content: newFunctionCode(templateId, description) },
          { path: functionSettingsFile(id), content: serializeSettings(settings) },
        ],
      });
      if (noRights) showInfoToast({ description: t("WHO_CAN_CALL.NO_RIGHTS") });
      close(false);
      onCreated(id);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("NEW_FUNCTION.FAILED") });
    }
  };

  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="max-w-lg">
        <DialogHeader className="flex-row items-center gap-4">
          <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl bg-primary/10 text-primary">
            <Zap className="h-5 w-5" />
          </span>
          <div className="min-w-0 flex-1 space-y-0.5">
            <DialogTitle className="tracking-tight">{t("NEW_FUNCTION.TITLE")}</DialogTitle>
            <DialogDescription>{withCode(t("NEW_FUNCTION.DESCRIPTION"))}</DialogDescription>
          </div>
        </DialogHeader>

        <div className="space-y-5">
          <div className="space-y-2">
            <Label htmlFor="fa-new-function-name">{t("NEW_FUNCTION.NAME")}</Label>
            <Input
              id="fa-new-function-name"
              placeholder={t("NEW_FUNCTION.NAME_PLACEHOLDER")}
              value={name}
              onChange={(event) => setName(event.target.value.toLowerCase())}
              onBlur={() => setTouched(true)}
            />
            {touched && problem && <p className="text-xs text-error">{problem}</p>}
          </div>

          <div className="space-y-2">
            <Label>{t("NEW_FUNCTION.TEMPLATE")}</Label>
            <ChoiceCards
              name="fa-template"
              label={t("NEW_FUNCTION.TEMPLATE")}
              value={templateId}
              onChange={setTemplateId}
              choices={FUNCTION_TEMPLATES.map((template) => ({
                value: template.id,
                title: t(template.titleKey),
                description: t(template.descriptionKey),
              }))}
            />
          </div>

          <div className="space-y-2">
            <Label htmlFor="fa-new-function-description">
              {t("NEW_FUNCTION.DESCRIPTION_LABEL")}{" "}
              <span className="font-normal text-low-emphasis">{t("NEW_FUNCTION.OPTIONAL")}</span>
            </Label>
            <Textarea
              id="fa-new-function-description"
              placeholder={t("NEW_FUNCTION.DESCRIPTION_PLACEHOLDER")}
              className="min-h-[72px] resize-none"
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
          </div>

          <p className="flex flex-wrap items-center gap-1.5 text-xs text-medium-emphasis">
            {withCode(t("NEW_FUNCTION.CREATES", { path: functionFile(id || "<name>") }))}
            <ChangeMark mark="A" />
            <span>{t("NEW_FUNCTION.UNTIL_COMMIT")}</span>
          </p>

          {!canCreatePermission && (
            <p className="text-xs text-warning-800" data-testid="new-function-no-rights">
              {t("WHO_CAN_CALL.NO_RIGHTS")}
            </p>
          )}

          <div className="flex items-center justify-end gap-2 pt-2">
            <Button
              type="button"
              variant="outline"
              onClick={() => close(false)}
              disabled={saveFiles.isPending}
            >
              {t("common:CANCEL")}
            </Button>
            <Button
              type="button"
              onClick={() => create()}
              disabled={saveFiles.isPending || !workspace}
              className="min-w-28"
            >
              {saveFiles.isPending ? t("NEW_FUNCTION.CREATING") : t("NEW_FUNCTION.CREATE")}
            </Button>
          </div>
        </div>
      </DialogContent>
    </Dialog>
  );
};

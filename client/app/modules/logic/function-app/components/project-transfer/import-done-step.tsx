import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Check } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import {
  FUNCTION_APP_MODULE,
  OS_SECRETS_PATH,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { OPEN_CONFIG_COMMAND } from "@/modules/logic/function-app/components/deploy-dialog/deploy-review";
import { openMerge, SCM_IDS } from "@/modules/logic/function-app/components/scm/scm-open";
import {
  runCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import {
  keptPackages,
  todoItems,
  type TodoItem,
} from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import type {
  IImportApplyResult,
  IImportPreview,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const LINK = "ml-auto shrink-0 font-medium text-primary hover:underline";

const Todo = ({
  item,
  index,
  onClose,
}: Readonly<{ item: TodoItem; index: number; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const run = (command: string, ...args: unknown[]) => {
    onClose();
    runCommand(command, ...args);
  };
  const text = () => {
    switch (item.kind) {
      case "edit":
        return t("TRANSFER.TODO_EDIT", { path: item.path });
      case "config":
        return t("TRANSFER.TODO_CONFIG", { name: item.name });
      case "secret":
        return t("TRANSFER.TODO_SECRET", { name: item.name });
      case "permission":
        return t("TRANSFER.TODO_PERMISSION", { name: item.name });
      default:
        return t("TRANSFER.TODO_ACCESS", { name: item.functionId });
    }
  };
  const action = () => {
    switch (item.kind) {
      case "edit":
        return (
          <button
            type="button"
            className={LINK}
            onClick={() => {
              onClose();
              openMerge(item.path);
            }}
          >
            {t("TRANSFER.OPEN_FILE")}
          </button>
        );
      case "config":
        return (
          <button type="button" className={LINK} onClick={() => run(OPEN_CONFIG_COMMAND)}>
            {t("TRANSFER.LINK_CONFIG")}
          </button>
        );
      case "secret":
        return (
          <Link to={scoped(OS_SECRETS_PATH)} className={LINK} onClick={onClose}>
            {t("TRANSFER.LINK_SECRETS")}
          </Link>
        );
      default:
        return (
          <button
            type="button"
            className={LINK}
            onClick={() => run(WORKBENCH_COMMANDS.OPEN_SETTINGS, { functionId: item.functionId })}
          >
            {t("TRANSFER.LINK_TRIGGER", { name: item.functionId })}
          </button>
        );
    }
  };
  return (
    <li
      className={cn(
        "flex items-center gap-2.5 rounded-md px-3 py-2 text-sm",
        item.kind === "access" ? "bg-muted" : "bg-warning-50",
      )}
    >
      <span>{`${index + 1}.`}</span>
      <span className="min-w-0 break-words">{text()}</span>
      {action()}
    </li>
  );
};

/** Import step 3: what changed in the draft, the to-do list before a deploy, and where to go next. */
export const ImportDoneStep = ({
  preview,
  result,
  onClose,
}: Readonly<{ preview: IImportPreview; result: IImportApplyResult; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const todos = todoItems(preview, result);
  const kept = [
    ...preview.files
      .filter((file) => file.status === "onlyHere" && result.removed === 0)
      .map((file) => file.path),
    ...keptPackages(preview, result),
  ];

  const go = (command: string, ...args: unknown[]) => {
    onClose();
    runCommand(command, ...args);
  };

  return (
    <div className="flex min-h-0 flex-col gap-4">
      <div className="flex items-center gap-3">
        <span className="grid h-10 w-10 place-items-center rounded-full bg-success/10">
          <Check className="h-5 w-5 text-success" aria-hidden="true" />
        </span>
        <div className="flex flex-col">
          <h2 className="text-xl font-semibold">{t("TRANSFER.DONE_TITLE")}</h2>
          <span className="text-sm text-medium-emphasis">{t("TRANSFER.DONE_TEXT")}</span>
        </div>
      </div>
      <div className="flex min-h-0 flex-col gap-4 overflow-y-auto">
        <ul className="shrink-0 divide-y rounded-lg border text-sm">
          <li className="flex flex-wrap gap-2.5 px-3 py-2.5">
            <strong>
              {t("TRANSFER.FILES_COUNT", { count: result.added + result.changed + result.removed })}
            </strong>
            <span className="text-medium-emphasis">
              {t("TRANSFER.DONE_FILES", {
                added: result.added,
                changed: result.changed,
                removed: result.removed,
                resolved: result.conflictsResolved,
              })}
            </span>
          </li>
          <li className="flex flex-wrap gap-2.5 px-3 py-2.5">
            <strong>{t("TRANSFER.PACKAGES_COUNT", { count: result.packages.length })}</strong>
            <span className="text-medium-emphasis">{result.packages.join(", ")}</span>
          </li>
          {kept.length > 0 && (
            <li className="flex flex-wrap gap-2.5 px-3 py-2.5">
              <strong>{t("TRANSFER.KEPT")}</strong>
              <span className="break-all text-medium-emphasis">{kept.join(" · ")}</span>
            </li>
          )}
        </ul>
        {todos.length > 0 && (
          <section className="flex shrink-0 flex-col gap-2">
            <h3 className="text-sm font-semibold">{t("TRANSFER.BEFORE_DEPLOY")}</h3>
            <ol className="flex flex-col gap-2">
              {todos.map((item, index) => (
                <Todo
                  key={`${item.kind}:${"name" in item ? item.name : ""}:${"path" in item ? item.path : ""}:${"functionId" in item ? item.functionId : ""}`}
                  item={item}
                  index={index}
                  onClose={onClose}
                />
              ))}
            </ol>
          </section>
        )}
      </div>
      <div className="flex flex-wrap items-center gap-2.5">
        <span className="text-xs text-medium-emphasis">{t("TRANSFER.UNDO")}</span>
        <span className="ml-auto flex gap-2">
          <Button variant="outline" onClick={() => go(WORKBENCH_COMMANDS.SHOW_VIEW, SCM_IDS.VIEW)}>
            {t("TRANSFER.REVIEW_IN_SCM")}
          </Button>
          <Button onClick={() => go(WORKBENCH_COMMANDS.DEPLOY)}>{t("TRANSFER.DEPLOY")}</Button>
        </span>
      </div>
    </div>
  );
};

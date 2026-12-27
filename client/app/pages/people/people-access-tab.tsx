import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { AlertTriangle, ArrowLeft, BookMinus, Package, Settings, Users } from "lucide-react";
import { tStatic, useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { useProjectFeatures, useSaveProjectAccess } from "@/hooks/use-project-access";
import { cn } from "@/lib/utils";
import type { SharedEnvironment } from "@/models/people";
import type { IMenuGrant, IProjectFeature } from "@blocks-identifier/models/project-access.model";
import {
  I18N_MODULE,
  PROJECT_ACTION_KEYS,
  PROJECT_MENU_KEYS,
  PROJECT_WARNING_KEYS,
  textOf,
  environmentName,
  environmentShortName,
  featureName,
  featureNote,
  groupName,
  operationName,
  operationWarning,
} from "./project-access/access-labels";
import { AccessTable, type AccessColumn } from "./project-access/access-table";
import { AllMenusTable, type MenuGroup } from "./project-access/all-menus-table";
import {
  EMPTY_ENV,
  envChanges,
  fromStored,
  groupFeatures,
  holdsAnyIn,
  sameEnv,
  setEnvironmentLevel,
  setLevel,
  setMenuAll,
  toStored,
  toggleGrant,
  countEnvChanges,
  type EnvDraft,
  type Level,
  type MenuChange,
} from "./project-access/grant-model";
import { MenuList, type ProjectMenuRow, type Selection } from "./project-access/menu-list";
import { SensitiveAccessDialog } from "./project-access/sensitive-access-dialog";
import { sensitiveChanges } from "./project-access/sensitive-changes";

const PROJECT_KEY = "project";
const NARROW_PX = 760;
const SUMMARY_AFTER = 6;
/** Menus that reach platform-wide data when granted in the root project (§4 Special cases). */
const ROOT_WIDE_FEATURES = new Set(["secrets", "users", "roles", "data-gateway"]);

const PROJECT_MENU_ICONS: Record<string, typeof Package> = {
  environments: Package,
  people: Users,
  repositories: BookMinus,
  settings: Settings,
};

export interface ProjectEnvironment {
  tenantId: string;
  environment: string;
}

export interface PeopleAccessTabProps {
  projectGroupId: string;
  userId: string;
  /** Only an owner can read or write another member's access, so the card is theirs alone. */
  isViewerOwner: boolean;
  /** Owners hold everything implicitly; there is nothing to grant them (C1). */
  isTargetOwner: boolean;
  /** The project menus and their actions: an owner's own GetMyAccess holds the whole catalog. */
  catalogMenus: IMenuGrant[];
  /** The person's project menu grants, from the People list. */
  accessPolicies: string[];
  /** The person's rows, with what they hold in each environment (`featureGrants`). */
  sharedEnvironments: SharedEnvironment[];
  /** Every environment of the project, in display order. */
  environments: ProjectEnvironment[];
  /** First name, or the email address when there is no name. */
  personName: string;
  /** The person has not accepted the invitation yet (H9). */
  isPending: boolean;
  isLoading?: boolean;
  isError?: boolean;
  onRetry?: () => void;
  /** On a narrow card, true while the second step (one menu) is open. */
  onDetailStepChange?: (detail: boolean) => void;
}

interface Draft {
  project: EnvDraft | null;
  envs: Record<string, EnvDraft>;
}

const EMPTY_DRAFT: Draft = { project: null, envs: {} };

/** True below 760 px of card width (§4 Phone). Without ResizeObserver the card stays wide. */
const useNarrow = (ref: React.RefObject<HTMLElement | null>) => {
  const [narrow, setNarrow] = useState(false);
  useEffect(() => {
    const element = ref.current;
    if (!element || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width ?? element.clientWidth;
      setNarrow(width > 0 && width < NARROW_PX);
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, [ref]);
  return narrow;
};

/** Error code of a refused save → the text of §6.3, with the person's name. */
const saveErrorText = (errors: unknown, personName: string): string => {
  const record =
    errors && typeof errors === "object"
      ? (errors as Record<string, unknown>)
      : ({} as Record<string, unknown>);
  if ("environment_not_shared" in record) {
    return tStatic(I18N_MODULE, "PROJECT_ACCESS.ERROR_ENVIRONMENT_NOT_SHARED", {
      person: personName,
    });
  }
  if ("unknown_operation" in record) {
    return tStatic(I18N_MODULE, "PROJECT_ACCESS.ERROR_UNKNOWN_OPERATION");
  }
  const first = Object.values(record).find(
    (value): value is string => typeof value === "string" && value.trim().length > 0,
  );
  return first ?? tStatic(I18N_MODULE, "PROJECT_ACCESS.ERROR_SAVE_FAILED");
};

/**
 * The "Project access" card of the person page (SPEC37 §4): a menu list on the left, the picked
 * menu by environment on the right, and a bottom bar with the changes. On a card narrower than
 * 760 px it is the same card in two steps. Editing sends nothing; Save sends one request with only
 * what changed. The API checks every grant again.
 */
const menuLabel = (change: MenuChange, isProject: boolean) =>
  isProject
    ? (textOf(PROJECT_MENU_KEYS, change.feature.id) ?? change.feature.id)
    : featureName(change.feature);
const opsText = (change: MenuChange, list: MenuChange["adds"], isProject: boolean) =>
  list
    .map((op) =>
      isProject
        ? (textOf(PROJECT_ACTION_KEYS, `${change.feature.id}::${op.id}`) ?? op.id)
        : operationName(change.feature.id, op),
    )
    .join(", ");
const warningsOf = (change: MenuChange, isProject: boolean) =>
  change.adds
    .map((op) =>
      isProject
        ? textOf(PROJECT_WARNING_KEYS, `${change.feature.id}::${op.id}`)
        : operationWarning(change.feature.id, op),
    )
    .filter((text): text is string => Boolean(text));

/** One menu of "What will change": what it adds, removes and warns about. */
const ChangeEntry = ({
  change,
  where,
  isProject,
}: {
  change: MenuChange;
  where: string;
  isProject: boolean;
}) => {
  const { t } = useT(I18N_MODULE);
  return (
    <li className="border-t py-2">
      <p>
        <span className="font-medium">{menuLabel(change, isProject)}</span>{" "}
        <span className="text-medium-emphasis">{where}</span>
      </p>
      {change.adds.length > 0 && (
        <p>{t("PROJECT_ACCESS.ADDS", { actions: opsText(change, change.adds, isProject) })}</p>
      )}
      {change.removes.length > 0 && (
        <p>
          {t("PROJECT_ACCESS.REMOVES", { actions: opsText(change, change.removes, isProject) })}
        </p>
      )}
      {warningsOf(change, isProject).map((warning) => (
        <p key={warning} className="flex items-center gap-1.5 text-xs text-warning-700">
          <AlertTriangle className="h-3 w-3 shrink-0" aria-hidden />
          {warning}
        </p>
      ))}
    </li>
  );
};

// Opens with "All console menus"; without console menus, with the first project menu.
const effectiveSelectionOf = (
  selection: Selection,
  features: IProjectFeature[],
  projectFeatures: { id: string }[],
): Selection =>
  selection.kind === "all" && features.length === 0 && projectFeatures[0]
    ? { kind: "project", id: projectFeatures[0].id }
    : selection;

const featuresFailed = (query: { isError: boolean; data?: { isSuccess?: boolean } }) =>
  query.isError || query.data?.isSuccess === false;

/** Whether a menu matches the search by its name or one of its actions. */
const matchesSearch = (
  lowerSearch: string,
  feature: IProjectFeature,
  name: string,
  isProject: boolean,
) => {
  if (!lowerSearch) return true;
  if (name.toLowerCase().includes(lowerSearch)) return true;
  return feature.operations.some((op) => {
    const label = isProject
      ? (textOf(PROJECT_ACTION_KEYS, `${feature.id}::${op.id}`) ?? op.id)
      : operationName(feature.id, op);
    return label.toLowerCase().includes(lowerSearch);
  });
};

/** Whether the picked row has unsaved changes. */
const selectionChanged = (
  item: Selection,
  projectMenus: MenuChange[],
  envMenus: MenuChange[][],
) => {
  if (item.kind === "all") return false;
  const changed = (menus: MenuChange[]) => menus.some((change) => change.feature.id === item.id);
  return item.kind === "project" ? changed(projectMenus) : envMenus.some(changed);
};

/** The feature the picked row stands for, if the selection is a menu. */
const selectedFeatureOf = (
  selection: Selection,
  features: IProjectFeature[],
  projectFeatures: IProjectFeature[],
): IProjectFeature | undefined => {
  if (selection.kind === "feature") return features.find((feature) => feature.id === selection.id);
  if (selection.kind === "project")
    return projectFeatures.find((feature) => feature.id === selection.id);
  return undefined;
};

export const PeopleAccessTab = ({
  projectGroupId,
  userId,
  isViewerOwner,
  isTargetOwner,
  catalogMenus,
  accessPolicies,
  sharedEnvironments,
  environments,
  personName,
  isPending,
  isLoading = false,
  isError = false,
  onRetry,
  onDetailStepChange,
}: PeopleAccessTabProps) => {
  const { t } = useT(I18N_MODULE);
  const cardRef = useRef<HTMLDivElement>(null);
  const narrow = useNarrow(cardRef);
  const featuresQuery = useProjectFeatures(projectGroupId, isViewerOwner && !isTargetOwner);
  const { mutateAsync: save, isPending: isSaving } = useSaveProjectAccess();

  const features: IProjectFeature[] = useMemo(
    () => featuresQuery.data?.features ?? [],
    [featuresQuery.data],
  );
  const [selection, setSelection] = useState<Selection>({ kind: "all" });
  const [step, setStep] = useState<"list" | "detail">("list");
  const [search, setSearch] = useState("");
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const [draft, setDraft] = useState<Draft>(EMPTY_DRAFT);
  const [showChanges, setShowChanges] = useState(false);
  const [justSaved, setJustSaved] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);
  // One request per click on "Save changes", also when it is clicked twice (C14).
  const savingRef = useRef(false);
  const saveButtonRef = useRef<HTMLButtonElement>(null);

  // Project menus as features of one "environment", so every rule is the same.
  const projectFeatures: ProjectMenuRow[] = useMemo(
    () =>
      catalogMenus.map((menu) => ({
        id: menu.menuId,
        name: textOf(PROJECT_MENU_KEYS, menu.menuId) ?? menu.menuId,
        icon: PROJECT_MENU_ICONS[menu.menuId] ?? Package,
        feature: {
          id: menu.menuId,
          rootOnly: false,
          operations: menu.actions.map((id) => ({ id })),
        },
      })),
    [catalogMenus],
  );
  const projectFeatureList = useMemo(
    () => projectFeatures.map((row) => row.feature),
    [projectFeatures],
  );

  const groups: MenuGroup[] = useMemo(
    () =>
      groupFeatures(features).map((group) => ({
        ...group,
        label: groupName(group.id, group.features[0]),
      })),
    [features],
  );

  const savedProject = useMemo(
    () => fromStored(accessPolicies, projectFeatureList),
    [accessPolicies, projectFeatureList],
  );
  const shared = useMemo(
    () => new Map(sharedEnvironments.map((env) => [env.tenantId, env])),
    [sharedEnvironments],
  );
  const savedEnvs = useMemo(() => {
    const result: Record<string, EnvDraft> = {};
    for (const env of environments) {
      result[env.tenantId] = shared.has(env.tenantId)
        ? fromStored(shared.get(env.tenantId)?.featureGrants, features)
        : EMPTY_ENV;
    }
    return result;
  }, [environments, shared, features]);

  const projectDraft = draft.project ?? savedProject;
  const envDraft = useCallback(
    (tenantId: string) => draft.envs[tenantId] ?? savedEnvs[tenantId] ?? EMPTY_ENV,
    [draft, savedEnvs],
  );

  const columns: AccessColumn[] = environments.map((env) => ({
    key: env.tenantId,
    short: environmentShortName(env.environment),
    full: environmentName(env.environment),
    enabled: shared.has(env.tenantId),
    saved: savedEnvs[env.tenantId] ?? EMPTY_ENV,
    draft: envDraft(env.tenantId),
  }));
  const projectColumn: AccessColumn = {
    key: PROJECT_KEY,
    short: t("PROJECT_ACCESS.WHOLE_PROJECT"),
    full: t("PROJECT_ACCESS.WHOLE_PROJECT"),
    enabled: true,
    saved: savedProject,
    draft: projectDraft,
  };

  // Changes against the saved state.
  const projectChanged = !sameEnv(projectDraft, savedProject, projectFeatureList);
  const changedEnvs = columns.filter(
    (column) => column.enabled && !sameEnv(column.draft, column.saved, features),
  );
  const projectChanges = envChanges(savedProject, projectDraft, projectFeatureList);
  const envChangeList = changedEnvs.map((column) => ({
    column,
    changes: envChanges(column.saved, column.draft, features),
  }));
  const changeCount =
    (projectChanged ? Math.max(projectChanges.menus.length, 1) : 0) +
    envChangeList.reduce((sum, entry) => sum + countEnvChanges(entry.changes, true), 0);
  const isDirty = changeCount > 0;

  const edit = (update: (current: Draft) => Draft) => {
    setJustSaved(false);
    setSaveError(null);
    setDraft((current) => update(current));
  };

  const editColumn = (columnKey: string, update: (current: EnvDraft) => EnvDraft) => {
    if (columnKey === PROJECT_KEY) {
      edit((current) => ({ ...current, project: update(current.project ?? savedProject) }));
      return;
    }
    if (!shared.has(columnKey)) return;
    edit((current) => ({
      ...current,
      envs: {
        ...current.envs,
        [columnKey]: update(current.envs[columnKey] ?? savedEnvs[columnKey] ?? EMPTY_ENV),
      },
    }));
  };

  // Opens with "All console menus"; without console menus, with the first project menu.
  const effectiveSelection = effectiveSelectionOf(selection, features, projectFeatures);

  const selectedFeature = selectedFeatureOf(effectiveSelection, features, projectFeatureList);

  useEffect(() => {
    onDetailStepChange?.(narrow && step === "detail");
  }, [narrow, step, onDetailStepChange]);

  const lowerSearch = search.trim().toLowerCase();
  const matches = (feature: IProjectFeature, name: string) =>
    matchesSearch(lowerSearch, feature, name, projectFeatureList.includes(feature));

  const isChanged = (item: Selection) =>
    selectionChanged(
      item,
      projectChanges.menus,
      envChangeList.map((entry) => entry.changes.menus),
    );

  const onSave = async () => {
    if (savingRef.current) return;
    savingRef.current = true;
    try {
      await sendSave();
    } finally {
      savingRef.current = false;
    }
  };

  // SPEC38 §6.4: newly given sensitive actions or a whole environment ask first.
  const sensitive = sensitiveChanges(columns, features);
  const onSaveClick = () => {
    if (sensitive.length > 0) {
      setConfirming(true);
      return;
    }
    void onSave();
  };
  // The box closes after the request: on success, and after an error, which the page then shows.
  const onConfirmSave = async () => {
    await onSave();
    setConfirming(false);
  };

  const sendSave = async () => {
    const payload: {
      projectGroupId: string;
      userId: string;
      project?: string[];
      environments?: Record<string, string[]>;
    } = { projectGroupId, userId };
    if (projectChanged) payload.project = toStored(projectDraft, projectFeatureList);
    if (changedEnvs.length > 0) {
      payload.environments = Object.fromEntries(
        changedEnvs.map((column) => [column.key, toStored(column.draft, features)]),
      );
    }
    setSaveError(null);
    try {
      const response = await save(payload);
      if (response?.isSuccess === false) {
        setSaveError(saveErrorText(response.errors, personName));
        return;
      }
      setDraft(EMPTY_DRAFT);
      setShowChanges(false);
      setJustSaved(true);
    } catch (error: unknown) {
      const errors =
        error && typeof error === "object" && "errors" in error
          ? (error as { errors: unknown }).errors
          : null;
      setSaveError(saveErrorText(errors, personName));
    }
  };

  // C1: not for a non-owner viewer, and not for the owner's own row.
  if (!isViewerOwner || isTargetOwner) return null;

  const header = (
    <CardHeader className="border-b p-5">
      <h2 className="text-base font-semibold">{t("PEOPLE_ACCESS_TAB.PROJECT_ACCESS")}</h2>
      <p className="mt-1 text-sm text-medium-emphasis">{t("PROJECT_ACCESS.PICK_A_MENU")}</p>
    </CardHeader>
  );

  if (isLoading || featuresQuery.isLoading) {
    return (
      <Card className="p-0" ref={cardRef}>
        {header}
        <CardContent className="flex flex-col gap-3 p-6" aria-busy="true">
          <Skeleton className="h-5 w-40" />
          <Skeleton className="h-24 w-full" />
          <Skeleton className="h-24 w-full" />
        </CardContent>
      </Card>
    );
  }

  if (isError || featuresFailed(featuresQuery)) {
    return (
      <Card className="p-0" ref={cardRef}>
        {header}
        <CardContent className="flex flex-col items-start gap-3 p-6">
          <p role="alert" className="text-sm">
            {t("PROJECT_ACCESS.COULD_NOT_LOAD")}
          </p>
          <Button
            variant="outline"
            onClick={() => {
              onRetry?.();
              void featuresQuery.refetch();
            }}
          >
            {t("PROJECT_ACCESS.TRY_AGAIN")}
          </Button>
        </CardContent>
      </Card>
    );
  }

  const isRoot = features.some((feature) => feature.rootOnly);
  const nothingGranted =
    !holdsAnyIn(projectDraft, projectFeatureList) &&
    columns.every((column) => !column.draft.full && !holdsAnyIn(column.draft, features));

  const rootNote = (group: MenuGroup) =>
    group.features.some((feature) => feature.rootOnly) ? t("PROJECT_ACCESS.ROOT_ONLY_NOTE") : null;

  const projectOpLabel = (featureId: string) => (operationId: string) =>
    textOf(PROJECT_ACTION_KEYS, `${featureId}::${operationId}`) ?? operationId;
  const projectOpWarning = (featureId: string) => (operationId: string) =>
    textOf(PROJECT_WARNING_KEYS, `${featureId}::${operationId}`);

  // H8: where migration works for this person: Full (`*`) in both environments.
  const migrationNote = () => {
    if (!projectDraft.grants.has("environments::migrate") && !projectDraft.full) return null;
    const full = columns.filter((column) => column.enabled && column.draft.full);
    const lacking = columns.filter((column) => column.enabled && !column.draft.full);
    if (full.length >= 2) {
      const names = full.map((column) => column.full).join(", ");
      return lacking.length > 0
        ? t("PROJECT_ACCESS.MIGRATION_BETWEEN_SOME", {
            person: personName,
            environments: names,
            missing: lacking.map((column) => column.full).join(", "),
          })
        : t("PROJECT_ACCESS.MIGRATION_BETWEEN", { person: personName, environments: names });
    }
    return t("PROJECT_ACCESS.MIGRATION_NOT_YET", {
      person: personName,
      count: full.length,
      environments: full.map((column) => column.full).join(", ") || "–",
    });
  };

  const rightPane = () => {
    if (effectiveSelection.kind === "all") {
      return (
        <div className="flex flex-col gap-3">
          <div>
            <p className="text-xs text-medium-emphasis">{t("PROJECT_ACCESS.CONSOLE_MENUS")}</p>
            <h3 className="text-lg font-semibold">{t("PROJECT_ACCESS.ALL_CONSOLE_MENUS")}</h3>
            <p className="text-sm text-medium-emphasis">{t("PROJECT_ACCESS.ALL_MENUS_HINT")}</p>
          </div>
          <AllMenusTable
            disabled={isSaving}
            features={features}
            groups={groups}
            columns={columns}
            onLevel={(columnKey, group, level: Exclude<Level, "custom">) =>
              editColumn(columnKey, (current) =>
                group
                  ? setLevel(current, features, group.features, level)
                  : setEnvironmentLevel(features, level),
              )
            }
          />
        </div>
      );
    }
    if (!selectedFeature) return null;
    const isProject = effectiveSelection.kind === "project";
    const feature = selectedFeature;
    const tableColumns = isProject ? [projectColumn] : columns;
    const group = groups.find((candidate) => candidate.features.includes(feature));
    const note = isProject ? null : featureNote(feature);
    const unshared = isProject ? [] : columns.filter((column) => !column.enabled);
    const migration = isProject && feature.id === "environments" ? migrationNote() : null;
    return (
      <div className="flex flex-col gap-3">
        <div>
          <p className="text-xs text-medium-emphasis">
            {isProject
              ? t("PROJECT_ACCESS.PROJECT_MENUS")
              : `${t("PROJECT_ACCESS.CONSOLE_MENUS")}, ${group?.label ?? ""}`}
          </p>
          <h3 className="text-lg font-semibold">
            {isProject
              ? (textOf(PROJECT_MENU_KEYS, feature.id) ?? feature.id)
              : featureName(feature)}
          </h3>
          {note && <p className="text-sm text-medium-emphasis">{note}</p>}
          {feature.rootOnly && (
            <p className="text-sm text-warning-700">{t("PROJECT_ACCESS.ROOT_ONLY_NOTE")}</p>
          )}
        </div>
        <AccessTable
          disabled={isSaving}
          feature={feature}
          columns={tableColumns}
          operationLabel={
            isProject
              ? projectOpLabel(feature.id)
              : (operationId) =>
                  operationName(
                    feature.id,
                    feature.operations.find((op) => op.id === operationId) ?? { id: operationId },
                  )
          }
          operationWarning={
            isProject
              ? projectOpWarning(feature.id)
              : (operationId) =>
                  operationWarning(
                    feature.id,
                    feature.operations.find((op) => op.id === operationId) ?? { id: operationId },
                  )
          }
          onToggle={(columnKey, operationId, checked) =>
            editColumn(columnKey, (current) =>
              toggleGrant(
                current,
                isProject ? projectFeatureList : features,
                feature,
                operationId,
                checked,
              ),
            )
          }
          onToggleAll={(columnKey, checked) =>
            editColumn(columnKey, (current) =>
              setMenuAll(current, isProject ? projectFeatureList : features, feature, checked),
            )
          }
        />
        {migration && (
          <p role="note" className="text-sm">
            {migration}
          </p>
        )}
        {unshared.map((column) => (
          <p key={column.key} className="text-sm text-medium-emphasis">
            {t("PROJECT_ACCESS.NOT_IN_ENVIRONMENT", {
              person: personName,
              environment: column.full,
            })}
          </p>
        ))}
      </div>
    );
  };

  const changesPanel = (
    <section
      aria-label={t("PROJECT_ACCESS.WHAT_WILL_CHANGE")}
      className="max-h-80 overflow-y-auto border-t bg-surface px-5 py-3 text-sm"
    >
      <h3 className="pb-1 font-medium">{t("PROJECT_ACCESS.WHAT_WILL_CHANGE")}</h3>
      <ul>
        {projectChanges.menus.map((change) => (
          <ChangeEntry
            key={`p-${change.feature.id}`}
            change={change}
            isProject
            where={t("PROJECT_ACCESS.IN_THE_WHOLE_PROJECT")}
          />
        ))}
        {envChangeList.map(({ column, changes }) => {
          const where = t("PROJECT_ACCESS.IN_ENVIRONMENT", { environment: column.full });
          if (changes.becomesFull) {
            return (
              <li key={column.key} className="border-t py-2">
                <p className="font-medium">{column.full}</p>
                <p>{t("PROJECT_ACCESS.NOW_FULL")}</p>
                <p className="flex items-center gap-1.5 text-xs text-warning-700">
                  <AlertTriangle className="h-3 w-3 shrink-0" aria-hidden />
                  {t("PROJECT_ACCESS.INCLUDES_SECRET_VALUES")}
                </p>
              </li>
            );
          }
          if (changes.menus.length > SUMMARY_AFTER) {
            const adds = changes.menus.reduce((sum, change) => sum + change.adds.length, 0);
            const removes = changes.menus.reduce((sum, change) => sum + change.removes.length, 0);
            return (
              <li key={column.key} className="border-t py-2">
                <p>
                  {t("PROJECT_ACCESS.MANY_MENUS_CHANGE", {
                    count: changes.menus.length,
                    environment: column.full,
                    adds,
                    removes,
                  })}
                </p>
              </li>
            );
          }
          return changes.menus.map((change) => (
            <ChangeEntry
              key={`${column.key}-${change.feature.id}`}
              change={change}
              isProject={false}
              where={where}
            />
          ));
        })}
      </ul>
    </section>
  );

  let status = t("PROJECT_ACCESS.NO_UNSAVED_CHANGES");
  if (justSaved) status = t("PROJECT_ACCESS.SAVED");
  else if (isDirty) status = t("PROJECT_ACCESS.CHANGES_NOT_SAVED", { count: changeCount });

  const list = (
    <MenuList
      search={search}
      onSearch={setSearch}
      projectMenus={projectFeatures}
      projectColumn={projectColumn}
      groups={groups}
      features={features}
      columns={columns}
      selection={effectiveSelection}
      onSelect={(item) => {
        setSelection(item);
        setStep("detail");
      }}
      collapsed={collapsed}
      onToggleGroup={(groupId) =>
        setCollapsed((current) => {
          const next = new Set(current);
          if (next.has(groupId)) next.delete(groupId);
          else next.add(groupId);
          return next;
        })
      }
      featureName={featureName}
      rootWarning={(featureId) => isRoot && ROOT_WIDE_FEATURES.has(featureId)}
      rootNote={rootNote}
      matches={matches}
      isChanged={isChanged}
    />
  );

  const showList = !narrow || step === "list";
  const showDetail = !narrow || step === "detail";

  return (
    <Card className="overflow-hidden p-0" ref={cardRef}>
      {showList && header}
      {narrow && step === "detail" && (
        <div className="flex items-center justify-between gap-2 border-b px-3 py-2">
          <Button variant="ghost" className="min-h-11 gap-2" onClick={() => setStep("list")}>
            <ArrowLeft className="h-4 w-4" aria-hidden />
            {t("PROJECT_ACCESS.MENUS")}
          </Button>
          <span className="min-w-0 truncate text-sm text-medium-emphasis">{personName}</span>
        </div>
      )}
      {(nothingGranted || isRoot) && showList && (
        <div className="flex flex-col gap-2 px-5 pt-4">
          {nothingGranted && (
            <p className="rounded-lg border border-l-[3px] border-l-warning-500 bg-surface p-3 text-sm">
              {isPending
                ? t("PROJECT_ACCESS.PENDING_NOTHING_YET", { person: personName })
                : t("PROJECT_ACCESS.NOTHING_YET", { person: personName })}
            </p>
          )}
          {!nothingGranted && isPending && (
            <p className="text-sm text-medium-emphasis">
              {t("PROJECT_ACCESS.PENDING_APPLIES", { person: personName })}
            </p>
          )}
          {isRoot && (
            <p className="flex items-start gap-2 rounded-lg border border-l-[3px] border-l-warning-500 bg-surface p-3 text-sm">
              <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-warning-700" aria-hidden />
              {t("PROJECT_ACCESS.ROOT_PROJECT")}
            </p>
          )}
        </div>
      )}
      <CardContent
        className={cn(
          "grid gap-0 p-0",
          // The row must shrink to max-h, or the panes grow past it and are cut off without a scrollbar.
          !narrow &&
            "md:max-h-[70vh] md:grid-cols-[minmax(18rem,23rem)_minmax(0,1fr)] md:grid-rows-[minmax(0,1fr)]",
        )}
      >
        {showList && (
          <div className={cn("min-w-0 p-4", !narrow && "md:overflow-y-auto md:border-r")}>
            {list}
          </div>
        )}
        {showDetail && (
          <div className={cn("min-w-0 p-4", !narrow && "md:overflow-y-auto")}>{rightPane()}</div>
        )}
      </CardContent>
      {showChanges && isDirty && changesPanel}
      {saveError && (
        <p role="alert" className="border-t px-5 py-2 text-sm text-blocks-error-800">
          {saveError}
        </p>
      )}
      <div className="sticky bottom-0 flex flex-wrap items-center justify-between gap-3 border-t bg-white px-5 py-3">
        <div className="flex flex-wrap items-center gap-3 text-sm">
          <span role="status" aria-live="polite" className="text-medium-emphasis">
            {status}
          </span>
          {isDirty && (
            <Button
              variant="link"
              className="h-auto min-h-11 p-0"
              onClick={() => setShowChanges((value) => !value)}
            >
              {showChanges ? t("PROJECT_ACCESS.HIDE_CHANGES") : t("PROJECT_ACCESS.SEE_CHANGES")}
            </Button>
          )}
        </div>
        <div className="flex gap-2">
          <Button
            variant="outline"
            className="min-h-11"
            disabled={!isDirty || isSaving}
            onClick={() => {
              setDraft(EMPTY_DRAFT);
              setShowChanges(false);
              setSaveError(null);
            }}
          >
            {t("common:CANCEL")}
          </Button>
          <Button
            ref={saveButtonRef}
            className="min-h-11"
            disabled={!isDirty || isSaving}
            onClick={onSaveClick}
          >
            {isSaving ? t("PEOPLE_ACCESS_TAB.SAVING") : t("common:SAVE_CHANGES")}
          </Button>
        </div>
      </div>
      <SensitiveAccessDialog
        open={confirming}
        personName={personName}
        isPending={isPending}
        blocks={sensitive}
        isSaving={isSaving}
        onCancel={() => setConfirming(false)}
        onConfirm={() => void onConfirmSave()}
        returnFocusRef={saveButtonRef}
      />
    </Card>
  );
};

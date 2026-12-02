import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Label } from "@/components/ui-kits/label/label";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChipsInput } from "@/modules/logic/function-app/components/chips-input/chips-input";
import { Segmented } from "@/modules/logic/function-app/components/detail/trigger-cards";
import {
  MIDDLEWARE_TRIGGERS,
  ROUTE_METHODS,
  type FunctionAccess,
  type IMiddlewareMatch,
  type IRoleRule,
  type ITagRule,
} from "@/modules/logic/function-app/types/settings.types";

/** The environments a rule can name (the project's environment slots). */
export const ENVIRONMENTS = ["dev", "stg", "prod"] as const;

const TRIGGER_KEYS: Record<(typeof MIDDLEWARE_TRIGGERS)[number], string> = {
  http: "RULES.HTTP",
  action: "RULES.ACTION",
  schedule: "RULES.SCHEDULE",
  queue: "RULES.QUEUE",
  websocket: "RULES.WEBSOCKET",
};

const ROUTE_PATTERN = /^\/\S{0,255}$/;
const NAME_PATTERN = /^[A-Za-z0-9_.:-]{1,128}$/;

type TagMode = keyof ITagRule;
type RoleMode = keyof IRoleRule;

/** Turns a checkbox list into a rule value: nothing picked = no rule (any). */
const toggled = <T extends string>(current: readonly T[] | undefined, value: T, checked: boolean, order: readonly T[]): T[] | undefined => {
  const next = checked ? order.filter((item) => item === value || current?.includes(item)) : (current ?? []).filter((item) => item !== value);
  return next.length ? next : undefined;
};

const Rule = ({ title, hint, children }: { title: string; hint: string; children: ReactNode }) => (
  <div className="grid gap-2 border-t pt-4 md:grid-cols-[200px_minmax(0,1fr)]">
    <div className="flex flex-col gap-0.5">
      <span className="text-sm font-semibold">{title}</span>
      <span className="text-xs text-medium-emphasis">{hint}</span>
    </div>
    <div className="flex min-w-0 flex-col gap-2">{children}</div>
  </div>
);

const CheckList = <T extends string>({ options, values, onToggle, labels }: { options: readonly T[]; values: readonly T[] | undefined; onToggle: (value: T, checked: boolean) => void; labels: (value: T) => string }) => (
  <div className="flex flex-wrap gap-4">
    {options.map((option) => (
      <label key={option} className="flex items-center gap-2 text-sm">
        <Checkbox checked={values?.includes(option) ?? false} onCheckedChange={(checked) => onToggle(option, checked === true)} />
        <span>{labels(option)}</span>
      </label>
    ))}
  </div>
);

interface IRuleEditorProps {
  match: IMiddlewareMatch;
  onChange: (match: IMiddlewareMatch) => void;
  functionNames: string[];
  tagsInUse: string[];
}

/** "Runs when": every filled rule must match (AND); an empty rule allows any. */
export const RuleEditor = ({ match, onChange, functionNames, tagsInUse }: IRuleEditorProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const set = (patch: Partial<IMiddlewareMatch>) => onChange({ ...match, ...patch });
  const removeLabel = (name: string) => t("TRIGGER.REMOVE", { name });
  const tagMode: TagMode = (["any", "all", "none"] as const).find((mode) => match.tags?.[mode]?.length) ?? "any";
  const roleMode: RoleMode = match.roles?.all?.length ? "all" : "any";
  const anyText = t("RULES.ANY");
  const tagsLabel = t("RULES.TAGS");
  const rolesLabel = t("RULES.ROLES");

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="flex flex-col gap-0.5">
          <span className="text-base font-semibold">{t("RULES.TITLE")}</span>
          <span className="text-xs text-medium-emphasis">{t("RULES.HINT")}</span>
        </div>
        <Button size="sm" variant="outline" onClick={() => onChange({})}>
          {t("RULES.CLEAR")}
        </Button>
      </div>

      <Rule title={t("RULES.FUNCTIONS")} hint={t("RULES.FUNCTIONS_HINT")}>
        <div className="grid gap-3 md:grid-cols-2">
          <div className="space-y-1">
            <Label className="text-xs">{t("RULES.INCLUDE")}</Label>
            <ChipsInput
              label={t("RULES.INCLUDE")}
              values={match.functions?.include ?? []}
              onChange={(include) => set({ functions: { ...match.functions, include: include.length ? include : undefined } })}
              placeholder={t("RULES.ANY_FUNCTION")}
              suggestions={functionNames}
              pattern={NAME_PATTERN}
              removeLabel={removeLabel}
            />
          </div>
          <div className="space-y-1">
            <Label className="text-xs">{t("RULES.EXCLUDE")}</Label>
            <ChipsInput
              label={t("RULES.EXCLUDE")}
              values={match.functions?.exclude ?? []}
              onChange={(exclude) => set({ functions: { ...match.functions, exclude: exclude.length ? exclude : undefined } })}
              placeholder={t("RULES.NONE")}
              suggestions={functionNames}
              pattern={NAME_PATTERN}
              removeLabel={removeLabel}
            />
          </div>
        </div>
      </Rule>

      <Rule title={tagsLabel} hint={t("RULES.TAGS_HINT")}>
        <Segmented
          label={tagsLabel}
          value={tagMode}
          onChange={(mode) => set({ tags: match.tags?.[tagMode]?.length ? { [mode]: match.tags[tagMode] } : undefined })}
          options={[
            { value: "any", label: t("RULES.MODE_ANY") },
            { value: "all", label: t("RULES.MODE_ALL") },
            { value: "none", label: t("RULES.MODE_NONE") },
          ]}
        />
        <ChipsInput
          label={tagsLabel}
          values={match.tags?.[tagMode] ?? []}
          onChange={(tags) => set({ tags: tags.length ? { [tagMode]: tags } : undefined })}
          placeholder={anyText}
          suggestions={tagsInUse}
          pattern={NAME_PATTERN}
          removeLabel={removeLabel}
        />
      </Rule>

      <Rule title={t("RULES.ROUTES")} hint={t("RULES.WEB_ONLY")}>
        <ChipsInput
          label={t("RULES.ROUTES")}
          values={match.routes ?? []}
          onChange={(routes) => set({ routes: routes.length ? routes : undefined })}
          placeholder={t("RULES.ROUTE_PLACEHOLDER")}
          pattern={ROUTE_PATTERN}
          removeLabel={removeLabel}
        />
      </Rule>

      <Rule title={t("RULES.METHODS")} hint={t("RULES.WEB_ONLY")}>
        <CheckList options={ROUTE_METHODS} values={match.methods} labels={(value) => value} onToggle={(value, checked) => set({ methods: toggled(match.methods, value, checked, ROUTE_METHODS) })} />
        {!match.methods && <span className="text-xs text-medium-emphasis">{anyText}</span>}
      </Rule>

      <Rule title={t("RULES.TRIGGERS")} hint={t("RULES.TRIGGERS_HINT")}>
        <CheckList
          options={MIDDLEWARE_TRIGGERS}
          values={match.triggers}
          labels={(value) => t(TRIGGER_KEYS[value])}
          onToggle={(value, checked) => set({ triggers: toggled(match.triggers, value, checked, MIDDLEWARE_TRIGGERS) })}
        />
      </Rule>

      <Rule title={t("RULES.ACCESS")} hint={t("RULES.ACCESS_HINT")}>
        <CheckList<FunctionAccess>
          options={["public", "private"]}
          values={match.access}
          labels={(value) => (value === "public" ? t("RULES.PUBLIC") : t("RULES.PRIVATE"))}
          onToggle={(value, checked) => set({ access: toggled(match.access, value, checked, ["public", "private"]) })}
        />
      </Rule>

      <Rule title={t("RULES.ENVIRONMENTS")} hint={t("RULES.ENVIRONMENTS_HINT")}>
        <CheckList
          options={ENVIRONMENTS}
          values={match.environments as (typeof ENVIRONMENTS)[number][] | undefined}
          labels={(value) => value}
          onToggle={(value, checked) => set({ environments: toggled(match.environments, value, checked, ENVIRONMENTS) })}
        />
        {!match.environments && <span className="text-xs text-medium-emphasis">{anyText}</span>}
      </Rule>

      <Rule title={rolesLabel} hint={t("RULES.ROLES_HINT")}>
        <Segmented
          label={rolesLabel}
          value={roleMode}
          onChange={(mode) => set({ roles: match.roles?.[roleMode]?.length ? { [mode]: match.roles[roleMode] } : undefined })}
          options={[
            { value: "any", label: t("RULES.MODE_ANY") },
            { value: "all", label: t("RULES.MODE_ALL") },
          ]}
        />
        <ChipsInput
          label={rolesLabel}
          values={match.roles?.[roleMode] ?? []}
          onChange={(roles) => set({ roles: roles.length ? { [roleMode]: roles } : undefined })}
          placeholder={t("RULES.ANY_ROLE")}
          pattern={NAME_PATTERN}
          removeLabel={removeLabel}
        />
      </Rule>
    </div>
  );
};

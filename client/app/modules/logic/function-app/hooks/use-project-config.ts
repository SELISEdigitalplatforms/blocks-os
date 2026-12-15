import { useMemo } from "react";
import { projectUses, type IProjectUses } from "@/modules/logic/function-app/components/settings-editor/model/project-reads";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useConfigStatus } from "@/modules/logic/function-app/hooks/use-config-status";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { SecretReason } from "@/modules/logic/function-app/types/function-app.types";

const byName = (a: string, b: string) => a.localeCompare(b);

export interface IConfigValueRow {
  name: string;
  /** The saved value; undefined when no value is saved under the name. */
  value?: string;
  isSet: boolean;
  /** Ids of the functions that read the name. */
  usedBy: string[];
}

export interface ISecretRow {
  name: string;
  /** null while the status loads or could not be read. */
  isSet: boolean | null;
  reason?: SecretReason | null;
  usedBy: string[];
}

/** Uses of the whole project from the working copy files: what each function reads, and who reads each name. */
export const useProjectUses = (): IProjectUses & { isLoading: boolean } => {
  const { workspace, snapshot, functions, activeMiddleware, isLoading } = useAppModel();
  const uses = useMemo(() => projectUses(functions, activeMiddleware, workspace, snapshot), [functions, activeMiddleware, workspace, snapshot]);
  return { ...uses, isLoading };
};

/**
 * The project's config values and secrets with who reads each: saved values plus the names the code reads that have
 * none. Config is set when a value is saved; a secret by the OS status (never a value).
 */
export const useProjectConfig = () => {
  const uses = useProjectUses();
  const settings = useFunctionAppSettings();
  const secretNames = useMemo(() => [...uses.secrets.keys()].sort(byName), [uses.secrets]);
  const status = useConfigStatus([], secretNames);
  const saved = settings.data?.config;

  const config = useMemo<IConfigValueRow[]>(() => {
    const names = new Set([...Object.keys(saved ?? {}), ...uses.config.keys()]);
    return [...names].sort(byName).map((name) => {
      const has = saved !== undefined && Object.hasOwn(saved, name);
      return { name, value: has ? saved[name] : undefined, isSet: has, usedBy: uses.config.get(name) ?? [] };
    });
  }, [saved, uses.config]);

  const secrets = useMemo<ISecretRow[]>(
    () =>
      secretNames.map((name) => ({
        name,
        isSet: status.data ? (status.data.secrets[name]?.set ?? false) : null,
        reason: status.data?.secrets[name]?.reason,
        usedBy: uses.secrets.get(name) ?? [],
      })),
    [secretNames, status.data, uses.secrets],
  );

  /** Names the code reads that have no value yet (config only counts once the settings loaded). */
  const missingConfig = saved ? config.filter((row) => !row.isSet && row.usedBy.length > 0) : [];
  const missingSecrets = secrets.filter((row) => row.isSet === false);

  /** How many names a function reads that are not set (for the All functions list and the Uses menu). */
  const notSetFor = (functionId: string) => {
    const fn = uses.byFunction.get(functionId);
    if (!fn) return 0;
    const config = fn.config.filter(({ name }) => saved !== undefined && !Object.hasOwn(saved, name)).length;
    const secret = fn.secrets.filter(({ name }) => status.data?.secrets[name]?.set === false).length;
    return config + secret;
  };

  return {
    ...uses,
    config,
    secrets,
    missingConfig,
    missingSecrets,
    notSetFor,
    isLoading: uses.isLoading || settings.isLoading,
    isError: settings.isError || status.isError,
    refetch: () => Promise.all([settings.refetch(), status.refetch()]),
    configIsSet: (name: string) => (saved ? Object.hasOwn(saved, name) : null),
    secretIsSet: (name: string) => (status.data ? (status.data.secrets[name]?.set ?? false) : null),
    settingsVersion: settings.data?.version,
  };
};

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo } from "react";
import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import { crossSchemaAccessLevelOf, platformDataAccessService, type PlatformSchema } from "../../data-access.service";
import type { IDeletePolicyPayload } from "../models/data-service";

export const useGetPolicyData = ({ entityName, projectKey, schemaId, enabled = true }: { entityName: string; projectKey: string; schemaId?: string; enabled?: boolean }) =>
  useQuery({ queryKey: ["platform-data-access-policies", schemaId, entityName, projectKey], queryFn: () => platformDataAccessService.getPolicies(schemaId ?? ""), enabled: enabled && !!schemaId });

const refreshAccessData = (client: ReturnType<typeof useQueryClient>) => {
  void client.invalidateQueries({ queryKey: ["platform-data-access-policies"] });
  void client.invalidateQueries({ queryKey: ["platform-data-access-schemas"] });
};

export const useSetRowColumnPermission = (_schemaId?: string) => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.configure, onSuccess: () => refreshAccessData(client) });
};

export const useCreatePolicy = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.create, onSuccess: () => refreshAccessData(client) });
};

export const useUpdatePolicy = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.update, onSuccess: () => refreshAccessData(client) });
};

/** Rules and defaults live on the schema list's fields, so saving one refreshes the list. */
export const useSavePlatformValidation = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.saveValidation, onSuccess: () => client.invalidateQueries({ queryKey: ["platform-data-access-schemas"] }) });
};

export const useSetPlatformFieldDefault = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.setFieldDefault, onSuccess: () => client.invalidateQueries({ queryKey: ["platform-data-access-schemas"] }) });
};

export const useBulkPlatformValidation = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.bulkValidation, onSuccess: () => client.invalidateQueries({ queryKey: ["platform-data-access-schemas"] }) });
};

export const useBulkPlatformFieldDefault = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: platformDataAccessService.bulkFieldDefault, onSuccess: () => client.invalidateQueries({ queryKey: ["platform-data-access-schemas"] }) });
};

export const useDeletePolicy = () => {
  const client = useQueryClient();
  return useMutation({ mutationFn: (payload: IDeletePolicyPayload) => platformDataAccessService.delete(payload.itemId), onSuccess: () => client.invalidateQueries({ queryKey: ["platform-data-access-policies"] }) });
};

/** A platform schema as a lookup target: a system entity with its top-level properties. */
const toReferenceTarget = (schema: PlatformSchema): PolicyReferenceTargetSchema => ({
  schemaName: schema.schemaName,
  isSystemEntity: true,
  fields: schema.fields.map((field) => ({ name: field.name, type: field.type, isArray: field.isArray })),
});

/**
 * What the access rule editor needs for "exists in another schema" rules: the platform's level (the same on every
 * platform schema; absent reads as Off) and the schemas a lookup may look into. Shares the page's schema list.
 */
export const usePlatformCrossSchemaAccessOptions = () => {
  const { data } = useQuery({ queryKey: ["platform-data-access-schemas"], queryFn: platformDataAccessService.getSchemas });
  const list = data?.data;
  const schemas = useMemo(() => list?.map(toReferenceTarget), [list]);
  return { level: crossSchemaAccessLevelOf(list), schemas };
};

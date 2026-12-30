import {
  IImportFile,
  ISchemaDataExportPayload,
} from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo } from "react";
import {
  buildClientSchema,
  getIntrospectionQuery,
  type IntrospectionQuery,
} from "graphql";
import {
  ICreateSchemaFieldValidationPayload,
  ICreateSchemaIndexPayload,
  ICreateSchemaPayload,
  IField,
  IDeleteMockDataPayload,
  IDeletePolicyPayload,
  IDeleteSchemaFieldValidationPayload,
  IDeleteSchemaIndexPayload,
  IExecuteGraphQLPayload,
  IGetSchemaFieldValidationPayload,
  IGetSchemaListPayload,
  ISchemaExportPayload,
  ISetFieldDefaultPayload,
  IUpdateSchemaFieldValidationPayload,
  IUpdateSchemaStructure,
} from "@/modules/data/data-gateway/models/data-service";
import {
  configurationService,
} from "@/modules/data/data-gateway/services/configuration.service";
import { HttpError } from "@/modules/data/lib/http";
import { useCan } from "@/lib/feature-access/feature-access-context";
import type { IDataImportPayload } from "@/modules/data/data-gateway/models/data-import";
import { normalizeSchemaFields } from "@/modules/data/data-gateway/utils/schema-normalization";
import { variableFieldsOf } from "@/modules/data/data-gateway/utils/variable-syntax";

const getProjectKey = () => useProjectStore.getState().selectedProject?.tenantId || "";

export const useGetDataServiceConfiguration = ({ enabled = true }: { enabled?: boolean } = {}) => {
  // Subscribe so deep-links re-fetch when selectedProject arrives (getState alone does not).
  const projectKey = useProjectStore().selectedProject?.tenantId || "";

  return useQuery({
    queryKey: ["data-service-config", "get", projectKey],
    queryFn: () => configurationService.getDataServiceDetails(),
    enabled: !!projectKey && enabled,
    retry: false,
    staleTime: 60_000,
  });
};

/**
 * The introspection goes through the gateway like any query, so it needs an operation on records
 * (SPEC37 Appendix B). Without one it would only be refused: the readers show what they show
 * without an answer.
 */
const useCanIntrospect = () => {
  const can = useCan();
  return can("data-gateway", "read-records") || can("data-gateway", "change-records");
};

/**
 * Re-reads the schema the gateway now serves into the caches the schema
 * preview, playground and explorer read from. Called after the live version
 * changes (publish or rollback).
 */
const refreshServedSchema = async (
  queryClient: ReturnType<typeof useQueryClient>,
  projectKey: string,
  projectShortKey: string,
  canIntrospect: boolean,
) => {
  if (canIntrospect) {
    const rawIntrospection = await configurationService.executeGraphQLOperation(
      getIntrospectionQuery(),
    );

    // Readers (schema preview, playground drawer) key the raw introspection by tenantId,
    // while the client-schema query is keyed by slug — write each under its reader's key.
    if (projectKey) {
      queryClient.setQueryData(
        ["graphql-raw-introspection", projectKey],
        rawIntrospection,
      );
    }

    if (projectShortKey) {
      const introspectionData = (rawIntrospection as {
        data: IntrospectionQuery;
      }).data;
      queryClient.setQueryData(
        ["graphql-introspection", projectShortKey],
        buildClientSchema(introspectionData),
      );
    }
  }

  await queryClient.invalidateQueries({
    queryKey: ["graphql-raw-introspection"],
    refetchType: "none",
  });
  await queryClient.invalidateQueries({
    queryKey: ["graphql-introspection"],
    refetchType: "none",
  });
  await queryClient.invalidateQueries({
    queryKey: ["schema-version-history", projectKey],
  });
};

export const useSchemasReload = () => {
  const queryClient = useQueryClient();
  const selectedProject = useProjectStore().selectedProject;
  const projectShortKey = selectedProject?.tenantSlug || "";
  const projectKey = selectedProject?.tenantId || "";
  const canIntrospect = useCanIntrospect();

  return useMutation({
    mutationFn: () => configurationService.reloadSchemas(),
    onSettled: async (_data, error) => {
      // A failed publish changes nothing on the gateway, so the cached schema
      // is still current.
      if (error) return;

      await refreshServedSchema(queryClient, projectKey, projectShortKey, canIntrospect);
      await queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      // Both carry each schema's live state.
      await invalidateSchemaList(queryClient, projectKey);
      await invalidateSchemaDetailsForProject(queryClient, projectKey);
    },
  });
};

/**
 * The published schema versions that can be rolled back to, and which one is
 * live. Not retried: a role without the history permission gets a 403, and the
 * history popover reports that history is unavailable.
 */
export const useSchemaVersionHistory = ({ projectKey, enabled = true }: { projectKey: string; enabled?: boolean }) => {
  return useQuery({
    queryKey: ["schema-version-history", projectKey],
    queryFn: () => configurationService.getSchemaVersionHistory(),
    enabled: !!projectKey && enabled,
    retry: false,
  });
};

/**
 * Makes an earlier published version live again. Drafts are not touched; the
 * changes that version doesn't include become pending again.
 */
export const useSchemaRollback = () => {
  const queryClient = useQueryClient();
  const selectedProject = useProjectStore().selectedProject;
  const projectShortKey = selectedProject?.tenantSlug || "";
  const projectKey = selectedProject?.tenantId || "";
  const canIntrospect = useCanIntrospect();

  return useMutation({
    mutationFn: (version: number) => configurationService.rollbackSchemaVersion(version),
    onSuccess: async () => {
      await refreshServedSchema(queryClient, projectKey, projectShortKey, canIntrospect);
      await queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      // Both carry each schema's live state.
      await invalidateSchemaList(queryClient, projectKey);
      await invalidateSchemaDetailsForProject(queryClient, projectKey);
    },
  });
};

export const useSchemaList = ({
  keyword = "",
  pageNo = 1,
  pageSize = 10,
  sortDescending = true,
  sortBy = "CreatedDate",
  projectKey = "",
  schemaType = "",
}: IGetSchemaListPayload) => {
  return useQuery({
    queryKey: [
      "schema-list",
      keyword,
      pageNo,
      pageSize,
      sortDescending,
      sortBy,
      projectKey,
      schemaType,
    ],
    queryFn: () =>
      configurationService.getSchemaList({
        keyword,
        pageNo,
        pageSize,
        sortDescending,
        sortBy,
        projectKey,
        schemaType,
      }),
  });
};

export const useSecurityAndPerformanceSchemaList = ({
  keyword = "",
  pageNo = 1,
  pageSize = 10,
  sortDescending = true,
  sortBy = "CreatedDate",
  projectKey = "",
  schemaType = "",
}: IGetSchemaListPayload) => {
  return useQuery({
    queryKey: [
      "security-performance-schema-list",
      keyword,
      pageNo,
      pageSize,
      sortDescending,
      sortBy,
      projectKey,
      schemaType,
    ],
    queryFn: () =>
      configurationService.getSecurityAndPerformanceSchemaList({
        keyword,
        pageNo,
        pageSize,
        sortDescending,
        sortBy,
        projectKey,
        schemaType,
      }),
  });
};

/**
 * The schema-details request answered 404: no schema with that id is visible to this project (it was deleted,
 * is a system schema, or belongs to another tenant; the server answers all three the same way).
 */
export const isSchemaNotFound = (error: unknown): boolean =>
  error instanceof HttpError && error.status === 404;

/**
 * Retry for the schema-details queries. A 4xx answer is final (a missing schema stays missing), so it is not
 * repeated; a 5xx or a failed request gets the one retry the global default gives every query.
 */
export const shouldRetrySchemaDetails = (failureCount: number, error: unknown): boolean =>
  !(error instanceof HttpError && error.status >= 400 && error.status < 500) && failureCount < 1;

/**
 * Window focus and reconnect refetch a query with no data however fresh it is, so without this a schema
 * found missing would be asked for again (and flip back to loading) every time the tab regains focus.
 */
const refetchUnlessNotFound = (query: { state: { error: unknown } }): boolean =>
  !isSchemaNotFound(query.state.error);

/** One schema's details, shared by `useSchemaDetails` and the nested-property tree's `useQueries`. */
export const schemaDetailsQueryOptions = (id: string, projectKey: string, enabled = true) => ({
  queryKey: ["schema-details", id, projectKey] as const,
  queryFn: () => configurationService.getSchemaDetails(id, projectKey),
  enabled: !!id && !!projectKey && enabled,
  // Schema details include denormalized Child fields. Always refresh when a
  // schema view mounts so Entity expansions cannot reuse an older Child shape.
  refetchOnMount: "always" as const,
  retry: shouldRetrySchemaDetails,
  refetchOnWindowFocus: refetchUnlessNotFound,
  refetchOnReconnect: refetchUnlessNotFound,
});

export const useSchemaDetails = (
  id: string,
  projectKey: string,
  options?: { enabled?: boolean },
) => useQuery(schemaDetailsQueryOptions(id, projectKey, options?.enabled ?? true));

const invalidateSchemaList = (
  queryClient: ReturnType<typeof useQueryClient>,
  projectKey: string,
) =>
  queryClient.invalidateQueries({
    predicate: (query) => {
      const key = query.queryKey;
      if (!Array.isArray(key) || key[0] !== "schema-list") return false;
      // query key shape: ["schema-list", keyword, pageNo, pageSize, sortDescending, sortBy, projectKey, schemaType]
      const keyProject = key[6];
      return !projectKey || keyProject === projectKey;
    },
  });

/** Drops one schema's cached details, e.g. once it is deleted, so nothing serves or refetches them. */
export const removeSchemaDetails = (
  queryClient: ReturnType<typeof useQueryClient>,
  id: string,
  projectKey: string,
) => queryClient.removeQueries({ queryKey: ["schema-details", id, projectKey] });

/** Refreshes every list a schema appears in, after one is deleted or found to be gone. */
export const refreshSchemaLists = (
  queryClient: ReturnType<typeof useQueryClient>,
  projectKey: string,
) => {
  invalidateSchemaList(queryClient, projectKey);
  queryClient.invalidateQueries({
    queryKey: ["unadapted-change-logs", projectKey],
  });
  queryClient.invalidateQueries({
    queryKey: ["security-performance-schema-list", projectKey],
  });
};

const invalidateSchemaDetailsForProject = (
  queryClient: ReturnType<typeof useQueryClient>,
  projectKey: string,
) =>
  queryClient.invalidateQueries({
    predicate: (query) => {
      const key = query.queryKey;
      return (
        Array.isArray(key) &&
        key[0] === "schema-details" &&
        (!projectKey || key[2] === projectKey)
      );
    },
  });

export const useCreateSchema = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.createSchema,
    onSuccess: () => {
      invalidateSchemaList(queryClient, projectKey);
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["security-performance-schema-list", projectKey],
      });
    },
  });
};

export const useUpdateSchema = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.updateSchema,
    onSuccess: (_data, variables: ICreateSchemaPayload) => {
      const mutationProjectKey = variables.projectKey || projectKey;
      invalidateSchemaList(queryClient, mutationProjectKey);
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.itemId, mutationProjectKey],
      });
      // Child schema changes may alter every Entity that embeds that Child.
      invalidateSchemaDetailsForProject(queryClient, mutationProjectKey);
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", mutationProjectKey],
      });
    },
  });
};

export const useUpdateSchemaStructure = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.updateSchemaStructure,
    onSuccess: async (_data, variables: IUpdateSchemaStructure) => {
      const mutationProjectKey = variables.projectKey || projectKey;
      // A saved structure is a draft: the gateway keeps serving the published
      // version until the admin publishes, so nothing is reloaded here. The
      // change shows up in the "unpublished" count instead.
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaDefinitionItemId, mutationProjectKey],
      });
      // Updating a Child schema also refreshes the embedded reference fields of
      // every Entity that uses it. Mark all cached details for this project stale
      // so navigating back to an Entity fetches its updated hierarchy.
      invalidateSchemaDetailsForProject(queryClient, mutationProjectKey);
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", mutationProjectKey],
      });
    },
  });
};

export const useDeleteSchema = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: { id: string; projectKey: string }) =>
      configurationService.deleteSchema(payload),
    // The deleted schema's details are removed by the caller once the page has let go of its id
    // (removeSchemaDetails): removing them here, while the details view still watches that id,
    // made it fetch the deleted schema again.
    onSuccess: () => refreshSchemaLists(queryClient, projectKey),
  });
};

export const useSetDataAccess = (schemaId?: string) => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.setDataAccess,
    onSuccess: () => {
      invalidateSchemaList(queryClient, projectKey);
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["security-performance-schema-list", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["get-policy-data", projectKey],
      });
      if (schemaId) {
        queryClient.invalidateQueries({
          queryKey: ["schema-details", schemaId, projectKey],
        });
      }
    },
  });
};

export const useSetRowColumnPermission = (schemaId?: string) => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.setRowColumnPermissions,
    onSuccess: () => {
      invalidateSchemaList(queryClient, projectKey);
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["security-performance-schema-list", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["get-policy-data", projectKey],
      });
      if (schemaId) {
        queryClient.invalidateQueries({
          queryKey: ["schema-details", schemaId, projectKey],
        });
      }
    },
  });
};

export const useExecuteGraphQL = () => {
  return useMutation({
    mutationFn: (payload: IExecuteGraphQLPayload) =>
      configurationService.executeGraphQLOperation(payload.query),
  });
};

export const useGetMockData = () => {
  const projectKey = getProjectKey();

  return useQuery({
    queryKey: ["mock-data", projectKey],
    queryFn: () => configurationService.getMockData(),
  });
};

export const useDeleteMockData = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: IDeleteMockDataPayload) =>
      configurationService.deleteMockData(payload),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: ["mock-data", projectKey],
      });
    },
  });
};

/** Reuse across field/schema access drawers; avoids refetch on every mount (default staleTime is 0). */
const POLICY_DATA_STALE_TIME_MS = 2 * 60 * 1000;

export function getPolicyDataQueryOptions(
  entityName: string,
  projectKey: string,
) {
  return {
    queryKey: ["get-policy-data", entityName, projectKey] as const,
    queryFn: () => configurationService.getPolicy(entityName, projectKey),
    staleTime: POLICY_DATA_STALE_TIME_MS,
  };
}

export const useGetPolicyData = (option: {
  entityName: string;
  projectKey: string;
  enabled?: boolean;
}) => {
  return useQuery({
    ...getPolicyDataQueryOptions(option.entityName, option.projectKey),
    enabled:
      !!option.entityName && !!option.projectKey && (option.enabled ?? true),
  });
};

export const useCreatePolicy = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.createPolicy,
    onSuccess: (_data, variables) => {
      // The real key is ["get-policy-data", entityName, projectKey] —
      // `variables.schemaName` fills the slot a bare `[..., projectKey]`
      // prefix would skip, which otherwise never matches anything.
      queryClient.invalidateQueries({
        queryKey: ["get-policy-data", variables.schemaName, projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaId, projectKey],
      });
    },
  });
};

export const useUpdatePolicy = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: configurationService.updatePolicy,
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: ["get-policy-data", variables.schemaName, projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaId, projectKey],
      });
    },
  });
};

export const useDeletePolicy = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: IDeletePolicyPayload) =>
      configurationService.deletePolicy(payload),
    onSuccess: () => {
      // A delete only carries `itemId` + `projectKey`, not the entity the
      // policy belonged to, so the exact ["get-policy-data", entityName,
      // projectKey] key can't be built here — match it by predicate instead
      // of a `[..., projectKey]` prefix, which skips the entityName slot and
      // never matches anything.
      queryClient.invalidateQueries({
        predicate: (query) =>
          query.queryKey[0] === "get-policy-data" && query.queryKey[2] === projectKey,
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["schema-details", projectKey],
      });
    },
  });
};

export const useGetUnadaptedChangeLogs = (option: { projectKey: string }) => {
  return useQuery({
    queryKey: ["unadapted-change-logs", option.projectKey],
    queryFn: () =>
      configurationService.getUnadaptedChangeLogs({
        projectKey: option.projectKey,
      }),
  });
};

/**
 * The schemas with changes the live version doesn't include. Read from the
 * same query as the publish control's count, so it costs no extra request.
 */
export const usePendingSchemaIds = (projectKey: string): ReadonlySet<string> => {
  const { data } = useGetUnadaptedChangeLogs({ projectKey });
  return useMemo(
    () =>
      new Set(
        (data?.data ?? []).flatMap((log) => (log.schemaId ? [log.schemaId] : [])),
      ),
    [data],
  );
};

export const useGetSchemaFieldValidation = (
  option: IGetSchemaFieldValidationPayload,
) => {
  return useQuery({
    queryKey: [
      "schema-field-validation",
      option.schemaId,
      option.fieldName,
      option.projectKey,
    ],
    queryFn: () => configurationService.getSchemaFieldValidation(option),
    enabled:
      !!option.schemaId &&
      !!option.fieldName &&
      !!option.projectKey &&
      (option.enabled ?? true),
  });
};

export const useCreateSchemaFieldValidation = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: ICreateSchemaFieldValidationPayload) =>
      configurationService.createSchemaFieldValidation(payload),
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: [
          "schema-field-validation",
          variables.schemaId,
          variables.fieldName,
          variables.projectKey,
        ],
      });
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaId, projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
    },
  });
};

/**
 * The schema's name and property tree, for variables like {{Employee.FirstName}}. Reads the details the
 * page already loaded (same query key) without refetching on every panel open; nested tables pass the
 * root entity's id, since defaults and variables are per entity.
 */
export const useSchemaVariableContext = (schemaId: string, projectKey: string) => {
  const { data } = useQuery({
    queryKey: ["schema-details", schemaId, projectKey],
    queryFn: () => configurationService.getSchemaDetails(schemaId, projectKey),
    enabled: !!schemaId && !!projectKey,
    staleTime: 60_000,
    retry: shouldRetrySchemaDetails,
    refetchOnWindowFocus: refetchUnlessNotFound,
    refetchOnReconnect: refetchUnlessNotFound,
  });
  return useMemo(() => {
    const fields = normalizeSchemaFields(data?.data?.fields ?? []);
    return {
      schemaName: data?.data?.schemaName ?? "",
      fields: variableFieldsOf(fields),
      // "Only when" conditions on an Enum property pick from its values.
      enumValues: enumValuesOf(fields),
    };
  }, [data]);
};

/** Each Enum property's values, by full path. */
function enumValuesOf(fields: IField[], prefix = ""): Record<string, string[]> {
  const result: Record<string, string[]> = {};
  for (const field of fields) {
    const path = `${prefix}${field.name}`;
    if (field.enumValues?.length) result[path] = field.enumValues;
    if (field.fields?.length) Object.assign(result, enumValuesOf(field.fields, `${path}.`));
  }
  return result;
}

/**
 * The schemas a Reference or Must not exist in rule can point at (section 8): the tenant's entities, then the system
 * entities, searched on the server. Only fetched while the picker needs it.
 */
export const useReferenceTargets = (keyword: string, enabled = true, schemaName?: string) =>
  useQuery({
    queryKey: ["reference-targets", keyword, schemaName ?? ""],
    queryFn: () => configurationService.getReferenceTargets(keyword, schemaName),
    enabled,
    staleTime: 60_000,
  });

/**
 * The schemas an "exists in another schema" rule may look into, for the access rule editor: Entities then system
 * entities. Fetched only while `enabled` (the editor is open); undefined until they arrive.
 */
export const useReferenceSchemas = (enabled: boolean) => {
  const { data: targets } = useReferenceTargets("", enabled);
  const groups = targets?.data;
  return useMemo(
    () => (groups ? [...(groups.entities ?? []), ...(groups.systemEntities ?? [])] : undefined),
    [groups],
  );
};

export const useSetFieldDefault = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: ISetFieldDefaultPayload) => configurationService.setFieldDefault(payload),
    onSuccess: (_data, variables) => {
      const mutationProjectKey = variables.projectKey || projectKey;
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaId, mutationProjectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", mutationProjectKey],
      });
    },
  });
};

export const useDeleteSchemaFieldValidation = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (
      payload: IDeleteSchemaFieldValidationPayload & {
        schemaId?: string;
        fieldName?: string;
      },
    ) => {
      const { id, projectKey } = payload;
      return configurationService.deleteSchemaFieldValidation({
        id,
        projectKey,
      });
    },
    onSuccess: (_data, variables) => {
      if (variables.schemaId && variables.fieldName) {
        queryClient.invalidateQueries({
          queryKey: [
            "schema-field-validation",
            variables.schemaId,
            variables.fieldName,
            variables.projectKey,
          ],
        });
        queryClient.invalidateQueries({
          queryKey: ["schema-details", variables.schemaId, projectKey],
        });
        queryClient.invalidateQueries({
          queryKey: ["unadapted-change-logs", projectKey],
        });
      }
    },
  });
};

export const useUpdateSchemaFieldValidation = () => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationFn: (payload: IUpdateSchemaFieldValidationPayload) =>
      configurationService.updateSchemaFieldValidation(payload),
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: [
          "schema-field-validation",
          variables.schemaId,
          variables.fieldName,
          variables.projectKey,
        ],
      });
      queryClient.invalidateQueries({
        queryKey: ["schema-details", variables.schemaId, projectKey],
      });
      queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
    },
  });
};

export const useGenerateRegex = () => {
  return useMutation({
    mutationFn: (payload: { description: string }) =>
      configurationService.generateRegex(payload),
  });
};

export const useSchemaExport = () => {
  return useMutation({
    mutationFn: (payload: ISchemaExportPayload) =>
      configurationService.exportSchema(payload),
  });
};

/** Starts a schema data export (`POST schema-exchange/export-data`). */
export const useSchemaDataExport = () => {
  return useMutation({
    mutationFn: (payload: ISchemaDataExportPayload) =>
      configurationService.exportSchemaData(payload),
  });
};

/** Starts a data import from an uploaded file (`POST schema-exchange/import-data`). */
export const useDataImport = () => {
  return useMutation({
    mutationFn: (payload: IDataImportPayload) => configurationService.importData(payload),
  });
};

/**
 * Fetches the GraphQL introspection schema from the gateway and builds
 * a traversable GraphQLSchema object for autocompletion.
 */
export const useGraphQLIntrospection = (options: {
  projectShortKey: string;
  enabled?: boolean;
}) => {
  const canIntrospect = useCanIntrospect();
  return useQuery({
    queryKey: ["graphql-introspection", options.projectShortKey],
    queryFn: async () => {
      const result = await configurationService.executeGraphQLOperation(
        getIntrospectionQuery(),
      );
      // The gateway returns { data: { __schema: ... } }
      const introspectionData = (result as { data: IntrospectionQuery }).data;
      return buildClientSchema(introspectionData);
    },
    enabled: canIntrospect && (options.enabled ?? true) && !!options.projectShortKey,
    staleTime: 5 * 60 * 1000, // Cache for 5 minutes
    retry: 1,
  });
};

/** Raw introspection JSON for the Schemas drawer; cached until configurations reload invalidates it. */
export const useRawIntrospectionQuery = (options: {
  projectKey: string;
  enabled?: boolean;
}) => {
  const canIntrospect = useCanIntrospect();
  return useQuery({
    queryKey: ["graphql-raw-introspection", options.projectKey],
    queryFn: () =>
      configurationService.executeGraphQLOperation(
        getIntrospectionQuery(),
      ),
    enabled: canIntrospect && !!options.projectKey && (options.enabled ?? true),
    staleTime: Number.POSITIVE_INFINITY,
    gcTime: 30 * 60 * 1000,
    retry: 1,
  });
};

export const useSchemaIndexes = (
  schemaDefinitionItemId: string,
  options?: { enabled?: boolean },
) => {
  return useQuery({
    queryKey: ["schema-indexes", schemaDefinitionItemId],
    queryFn: () => configurationService.getSchemaIndexes(schemaDefinitionItemId),
    enabled: !!schemaDefinitionItemId && (options?.enabled ?? true),
    // The indexes tab is mounted when selected; always refresh to reflect
    // indexes created or removed elsewhere since the previous visit.
    refetchOnMount: "always",
  });
};

export const useCreateSchemaIndex = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (payload: ICreateSchemaIndexPayload) =>
      configurationService.createSchemaIndex(payload),
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: ["schema-indexes", variables.schemaDefinitionItemId],
      });
    },
  });
};

export const useDeleteSchemaIndex = () => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: (payload: IDeleteSchemaIndexPayload) =>
      configurationService.deleteSchemaIndex(payload),
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: ["schema-indexes", variables.schemaDefinitionItemId],
      });
    },
  });
};

/** The import review of an uploaded file. A mutation: it runs on the admin's click, never in the background. */
export const usePreviewSchemaImport = () =>
  useMutation({
    mutationKey: ["preview-schema-import"],
    mutationFn: configurationService.previewSchemaImport,
  });

export const useImportSchemaFile = (_payload: IImportFile) => {
  const queryClient = useQueryClient();
  const projectKey = getProjectKey();

  return useMutation({
    mutationKey: ["import-schema-file"],
    mutationFn: configurationService.importSchemaFile,
    onSuccess: async () => {
      // No introspection refresh here: an import only queues draft changes, so the schema the
      // gateway serves is unchanged. Publish and rollback refresh it (refreshServedSchema), and
      // the entries they seed have no queryFn, so refetching them would fail with "Missing queryFn".
      await invalidateSchemaList(queryClient, projectKey);
      await queryClient.invalidateQueries({
        queryKey: ["unadapted-change-logs", projectKey],
      });
      await queryClient.invalidateQueries({
        queryKey: ["security-performance-schema-list", projectKey],
      });
    },
  });
};

import { useCreateProjectFormState } from "@/components/create-project/utils";
import { buildCreateProjectPayload } from "@/utils/create-project-payload";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import {
  IRestoreProjectPayload,
  IUpdateProjectPayload,
  IValidateCnameProjectPayload,
} from "@/models/project.model";
import { projectService } from "@/services/project.service";
import { projectService as crossProjectService } from "@blocks-identifier/services/project.service";
import type { IMigrationRequest } from "@blocks-identifier/models/project.model";
import { useImpersonateStore, useProjectStore, tStatic } from "@seliseblocks/genesis-os";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";
import { useNavigate } from "react-router";

const GET_ASSETS_KEY = "get-assets";
const ENV_REPOSITORIES_KEY = "env-repositories";
const MIGRATION_STATUS_KEY = "migration-status";

export const useGetProjects = ({
  tenantGroupId,
  enabled = true,
}: {
  tenantGroupId?: string;
  enabled?: boolean;
}) => {
  const { setProjects } = useProjectStore();

  const query = useQuery({
    queryKey: ["identifier", "projects", tenantGroupId],
    queryFn: () => projectService.getProjects(0, 100, tenantGroupId),
    enabled: enabled,
    staleTime: 30 * 1000, // short, so lists do not show stale environments; mutations also invalidate
  });

  useEffect(() => {
    if (!query.data) return;
    const flattenedProjects = query.data.flatMap((group) => group.projects);
    setProjects(flattenedProjects);
  }, [query.data, setProjects]);

  return query;
};

export const useGetProject = () => {
  const { isInitialized, isImpersonated, impersonatedTenantId, originalTenantId } =
    useImpersonateStore();

  // The endpoint answers "the project of whoever I am", so the tenant the token
  // is scoped to is what identifies the response — key the cache on that, not on
  // a URL id the server never reads. Staying disabled until the impersonation
  // state is known keeps the request from firing against an unresolved token and
  // caching another tenant's project.
  const tenantId = isImpersonated ? impersonatedTenantId : originalTenantId;

  return useQuery({
    queryKey: ["identifier", "project", tenantId],
    queryFn: () => projectService.getProject(),
    enabled: isInitialized && Boolean(tenantId),
  });
};

export const useGetAssets = (
  tenantGroupId: string,
  page: number = 0,
  pageSize: number = 12,
  search: string = "",
) => {
  return useQuery({
    queryKey: [GET_ASSETS_KEY, tenantGroupId, page, pageSize, search],
    queryFn: () => crossProjectService.getAssets(tenantGroupId, page, pageSize, search),
    // Paging and searching are server side, so hold the previous page on screen while the
    // next one loads instead of dropping back to the skeleton on every keystroke.
    placeholderData: keepPreviousData,
  });
};

export const useAddAssets = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["assets", "add"],
    mutationFn: crossProjectService.addAssets,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: [GET_ASSETS_KEY] });
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
    },
  });
};

export const useDeleteAsset = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["assets", "delete"],
    mutationFn: crossProjectService.deleteAsset,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: [GET_ASSETS_KEY] });
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
    },
  });
};

export const useGetEnvRepositories = (projectKey: string) => {
  return useQuery({
    queryKey: [ENV_REPOSITORIES_KEY, projectKey],
    queryFn: () => crossProjectService.getEnvRepositories(),
    enabled: !!projectKey,
  });
};

export const useUpdateRepositories = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: [ENV_REPOSITORIES_KEY, "update"],
    mutationFn: crossProjectService.repoUpdate,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
    },
  });
};

export const useUpdateProject = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "project-update"],
    mutationFn: (payload: IUpdateProjectPayload) => crossProjectService.updateProject(payload),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["identifier", "project"] });
      queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
    },
  });
};

export const useUpdateTenantGroup = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "project-update-tenant-group"],
    mutationFn: (payload: { name: string; tenantGroupId: string }) =>
      crossProjectService.updateTenantGroup(payload),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
      queryClient.invalidateQueries({ queryKey: ["identifier", "project"] });
      queryClient.invalidateQueries({ queryKey: [GET_ASSETS_KEY] });
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
    },
  });
};

export const useValidateCNameProject = (options: IValidateCnameProjectPayload) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "projects", options],
    mutationFn: () => crossProjectService.validateCNameProject(options),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: ["identifier", "project"],
      });
    },
  });
};

export const useDisableProject = (options: { projectKey: string }) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "projects", "disable"],
    mutationFn: () => crossProjectService.disableProject(options),
    onSuccess: () => {
      // "project" is keyed by tenant id, so match the whole prefix.
      queryClient.invalidateQueries({ queryKey: ["identifier", "project"] });
      queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
      // Disabling an environment changes who has access and what the plan counts.
      queryClient.invalidateQueries({ queryKey: ["people"] });
      queryClient.invalidateQueries({ queryKey: ["subscription-usage"] });
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
    },
  });
};

export const useGetProjectStatus = (itemId?: string) => {
  return useQuery({
    queryKey: ["identifier", "project-status", itemId],
    queryFn: () => projectService.getProjectStatus(itemId as string),
    enabled: Boolean(itemId),
  });
};

export const useRestoreProject = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "project", "restore"],
    mutationFn: (payload: IRestoreProjectPayload) => projectService.restoreProject(payload),
    onSuccess: (_data, variables) => {
      queryClient.invalidateQueries({
        queryKey: ["identifier", "project-status", variables.itemId],
      });
      queryClient.invalidateQueries({ queryKey: ["identifier", "project"] });
    },
  });
};

// Environments are provisioned by a background worker, so the first refetch can miss the new one.
export const PROJECT_LATE_REFETCH_MS = 3000;

export const useCreateProject = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "projects", "create"],
    mutationFn: crossProjectService.createProject,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
      queryClient.invalidateQueries({ queryKey: [GET_ASSETS_KEY] });
      queryClient.invalidateQueries({ queryKey: [ENV_REPOSITORIES_KEY] });
      // One more refetch shortly after, so the new environment shows without a reload.
      setTimeout(() => {
        queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
      }, PROJECT_LATE_REFETCH_MS);
    },
  });
};

// The server only returns trackers with unfinished services, and the environments page treats
// one as ongoing for ten minutes after it was created.
export const MIGRATION_ONGOING_WINDOW_MS = 10 * 60 * 1000;
const MIGRATION_STATUS_POLL_MS = 5000;

export const useGetMigrationStatus = (tenantGroupId: string) => {
  return useQuery({
    queryKey: ["identifier", MIGRATION_STATUS_KEY, tenantGroupId],
    queryFn: () => crossProjectService.getMigrationStatus(tenantGroupId),
    enabled: !!tenantGroupId,
    // The completion push alone is not enough. The wizard redirects from the console layout to
    // the project layout, and genesis-os tears the notification socket down and rebuilds it on
    // that switch; a migration that finishes a couple of seconds later pushes into the gap and
    // SignalR does not replay it. Poll while a migration is in its ongoing window.
    refetchInterval: (query) => {
      const data = query.state.data;
      if (!Array.isArray(data)) return false;
      const cutoff = Date.now() - MIGRATION_ONGOING_WINDOW_MS;
      const hasOngoing = data.some(
        (d) => !!d.createdDate && new Date(d.createdDate).getTime() > cutoff,
      );
      return hasOngoing ? MIGRATION_STATUS_POLL_MS : false;
    },
  });
};

/** A run still working on its target: the environment card spins while one is the newest for it. */
export const isActiveMigrationRun = (status: string | undefined) =>
  status === "Queued" || status === "Running";

/** The migration runs of the project group (newest first). Polled while any run is still working. */
export const useGetMigrations = (tenantGroupId: string) => {
  return useQuery({
    // Under the status key, so the wizard's Migrate/Verify invalidations refresh it too.
    queryKey: ["identifier", MIGRATION_STATUS_KEY, "runs", tenantGroupId],
    queryFn: () => crossProjectService.getMigrations(tenantGroupId),
    enabled: !!tenantGroupId,
    refetchInterval: (query) => {
      const data = query.state.data;
      if (!Array.isArray(data)) return false;
      return data.some((run) => isActiveMigrationRun(run.status))
        ? MIGRATION_STATUS_POLL_MS
        : false;
    },
  });
};

/** Migration/Review: what the selected features would do in the target. Nothing is written. */
export const useReviewMigration = (payload: IMigrationRequest | undefined) => {
  return useQuery({
    queryKey: ["identifier", "migration", "review", payload],
    queryFn: () => crossProjectService.reviewMigration(payload as IMigrationRequest),
    enabled: !!payload,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });
};

export const useInitiateMigration = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "migration", "initiate"],
    mutationFn: crossProjectService.initiateMigration,
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: ["identifier", MIGRATION_STATUS_KEY],
      });
    },
  });
};

export const useVerifyMigration = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["identifier", "migration", "verify"],
    mutationFn: crossProjectService.verifyMigration,
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: ["identifier", MIGRATION_STATUS_KEY],
      });
      queryClient.invalidateQueries({ queryKey: ["identifier", "projects"] });
    },
  });
};

export const useProjectForm = () => {
  const navigate = useNavigate();
  const { isPending, mutateAsync } = useCreateProject();
  const { formData, resetFormData } = useCreateProjectFormState();
  const { setTenantGroup, setSelectedProject } = useProjectStore();
  const queryClient = useQueryClient();

  /**
   * Creates the project; `billingPlanCode` is the plan it starts on (omitted: the default plan). With `payFirst` the
   * project begins on the default plan and its billing page takes the owner to the checkout for the chosen one.
   */
  const saveProject = async (billingPlanCode?: string | null, payFirst = false) => {
    try {
      const environments = formData[2]?.environments || [];
      const assets = formData[1]?.assets || [];

      const response = await mutateAsync(
        buildCreateProjectPayload({
          name: formData[0].name,
          isAcceptBlocksTerms: formData[0].isAcceptBlocksTerms,
          isUseBlocksExclusively: formData[0].isUseBlocksExclusively,
          environments,
          assets,
          billingPlanCode,
        }),
      );
      if (response?.isSuccess) {
        showSuccessToast({
          description: tStatic("os.shared", "USE_PROJECT.YOUR_PROJECT_HAS_BEEN_CREATED"),
        });
        setTenantGroup(response.tenantGroupId);

        try {
          const projectGroups = await queryClient.fetchQuery({
            queryKey: ["identifier", "projects", response.tenantGroupId],
            queryFn: () => projectService.getProjects(0, 100, response.tenantGroupId),
            staleTime: 0,
          });

          if (
            projectGroups &&
            projectGroups.length > 0 &&
            projectGroups[0].projects &&
            projectGroups[0].projects.length > 0
          ) {
            setSelectedProject(projectGroups[0].projects[0]);
          }
        } catch {
          showErrorToast({ errors: response.errors });
        }

        if (billingPlanCode && payFirst) {
          // Router state, not the address: a link must not be able to start a plan change.
          navigate(`/app/project/${response.tenantGroupId}/subscription-usage`, {
            state: { startPlan: billingPlanCode },
          });
        } else {
          navigate(`/app/project/${response.tenantGroupId}/environments`);
        }
        resetFormData();
      } else {
        showErrorToast({ errors: response.errors });
      }
    } catch (error: unknown) {
      if (error && typeof error === "object" && "errors" in error) {
        showErrorToast({ errors: (error as { errors: unknown }).errors });
      }
    }
  };

  return {
    isPending,
    saveProject,
  };
};

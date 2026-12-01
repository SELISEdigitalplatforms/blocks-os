import { projectText } from "@/layouts/project-overview/project-text";
import { useDisableProject, useGetProjects, useRestoreProject } from "@/hooks/use-project";
import { environmentOptions } from "@/constants/environment-options";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import type { IProject } from "@/models/project.model";
import { type ConfirmProps, type PickerProps, type PickerTarget } from "@/pages/console/palette";
import { ConfirmStep, PickerEmpty, PickerLoading, PickerRow } from "@/pages/console/palette";

const environmentLabel = (project: IProject) =>
  environmentOptions.find((option) => option.value === project.environment)?.label ||
  project.environment;

const toTarget = (project: IProject): PickerTarget => ({
  id: project.itemId,
  name: environmentLabel(project),
  desc: project.name,
  payload: project,
});

/** Every environment in the current project group. Shared by both lifecycle flows below. */
export function EnvironmentPicker({ scopeId, onPick }: PickerProps) {
  const { data, isLoading } = useGetProjects({ tenantGroupId: scopeId, enabled: !!scopeId });

  if (isLoading) return <PickerLoading />;

  const environments = data?.[0]?.projects ?? [];
  if (environments.length === 0)
    return <PickerEmpty message={projectText("UI_NO_ENVIRONMENTS_IN_THIS_PROJECT")} />;

  return (
    <>
      {environments.map((project) => (
        <PickerRow key={project.itemId} target={toTarget(project)} onPick={onPick} />
      ))}
    </>
  );
}

export function RepairEnvironmentConfirm({ target, onDone, onCancel }: ConfirmProps) {
  const { mutateAsync, isPending } = useRestoreProject();

  const handleConfirm = async () => {
    try {
      const res = await mutateAsync({ itemId: target.id });
      if (res.isSuccess) {
        showSuccessToast({
          get title() {
            return projectText("UI_ENVIRONMENT_REPAIR");
          },
          get description() {
            return projectText("UI_SETUP_HAS_BEEN_RE_TRIGGERED_FOR_THIS_ENVIRONMENT");
          },
        });
        onDone();
        return;
      }
      showErrorToast({ errors: res.errors });
    } catch (error) {
      showErrorToast({ errors: isErrorWithErrors(error) ? error.errors : "Something went wrong" });
    }
  };

  return (
    <ConfirmStep
      title={projectText("UI_REPAIR_VALUE", { value0: String(target.name) })}
      body={
        <>
          <p>{projectText("UI_THIS_RE_RUNS_THE_FULL_SETUP_ROUTINE_FOR_THIS_ENVIRONMENT")}</p>
          <p className="mt-1">{projectText("UI_EXISTING_DATA_IS_LEFT_IN_PLACE")}</p>
        </>
      }
      confirmLabel={projectText("UI_REPAIR")}
      destructive={false}
      isPending={isPending}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    />
  );
}

export function DeactivateEnvironmentConfirm({ target, onDone, onCancel }: ConfirmProps) {
  const project = target.payload as IProject;
  const { mutateAsync, isPending } = useDisableProject({ projectKey: project.tenantId });

  const handleConfirm = async () => {
    try {
      const res = await mutateAsync();
      if (res.isSuccess) {
        showSuccessToast({
          get title() {
            return projectText("UI_ENVIRONMENT_DEACTIVATED");
          },
          description: projectText("UI_VALUE_IS_NO_LONGER_SERVING_TRAFFIC", {
            value0: String(target.name),
          }),
        });
        onDone();
        return;
      }
      showErrorToast({ errors: res.errors });
    } catch (error) {
      showErrorToast({ errors: isErrorWithErrors(error) ? error.errors : "Something went wrong" });
    }
  };

  return (
    <ConfirmStep
      title={projectText("UI_DEACTIVATE_VALUE", { value0: String(target.name) })}
      body={
        <>
          <p>
            {projectText("UI_APPLICATIONS_POINTED_AT")}
            <span className="font-medium">{project.name}</span>&apos;s {target.name}{" "}
            {projectText("UI_ENVIRONMENT_STOP_BEING_SERVED")}
          </p>
          <p className="mt-1">
            {projectText("UI_ITS_DATA_IS_KEPT_BUT_THE_ENVIRONMENT_GOES_OFFLINE_UNTIL_RE_ENABLED")}
          </p>
        </>
      }
      confirmLabel={projectText("UI_DEACTIVATE")}
      isPending={isPending}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    />
  );
}

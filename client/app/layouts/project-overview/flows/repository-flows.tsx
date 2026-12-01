import { projectText } from "@/layouts/project-overview/project-text";
import { useDeleteAsset, useGetAssets } from "@/hooks/use-project";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import type { IResource } from "@blocks-identifier/models/project.model";
import { type ConfirmProps, type PickerProps, type PickerTarget } from "@/pages/console/palette";
import { ConfirmStep, PickerEmpty, PickerLoading, PickerRow } from "@/pages/console/palette";

/** One page wide enough to hold any project's repositories; cmdk narrows it from there. */
const PICKER_PAGE_SIZE = 100;

const toTarget = (resource: IResource): PickerTarget => ({
  id: resource.resourceId,
  name: resource.name,
  desc: resource.link,
  payload: resource,
});

export function RepositoryPicker({ scopeId, onPick }: PickerProps) {
  const { data, isLoading } = useGetAssets(scopeId, 0, PICKER_PAGE_SIZE);

  if (isLoading) return <PickerLoading />;

  const resources = data?.assets?.resources ?? [];
  if (resources.length === 0) {
    return <PickerEmpty message={projectText("UI_NO_REPOSITORIES_CONNECTED_TO_THIS_PROJECT")} />;
  }

  return (
    <>
      {resources.map((resource) => (
        <PickerRow key={resource.resourceId} target={toTarget(resource)} onPick={onPick} />
      ))}
    </>
  );
}

export function DeleteRepositoryConfirm({ scopeId, target, onDone, onCancel }: ConfirmProps) {
  const { mutateAsync, isPending } = useDeleteAsset();

  const handleConfirm = async () => {
    try {
      await mutateAsync({ tenantGroupId: scopeId, resourceId: target.id });
      showSuccessToast({
        get description() {
          return projectText("UI_REPOSITORY_REMOVED_SUCCESSFULLY");
        },
      });
      onDone();
    } catch (error) {
      showErrorToast({ errors: error });
    }
  };

  return (
    <ConfirmStep
      title={projectText("UI_REMOVE_VALUE", { value0: String(target.name) })}
      body={
        <>
          <p>
            {projectText(
              "UI_THIS_DISCONNECTS_THE_REPOSITORY_AND_TEARS_DOWN_ITS_RUNNING_DEPLOYMENTS",
            )}
          </p>
          <p className="mt-1">
            {projectText("UI_THE_REPOSITORY_ITSELF_IS_ARCHIVED_NOT_DELETED_FROM_YOUR_GIT_HOST")}
          </p>
        </>
      }
      confirmLabel={projectText("UI_REMOVE_REPOSITORY")}
      isPending={isPending}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    />
  );
}

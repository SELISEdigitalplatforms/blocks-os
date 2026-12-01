import { useNavigate } from "react-router";

export function useProjectOverviewRedirect({ tenantGroupId }: { tenantGroupId: string }) {
  const navigate = useNavigate();
  return {
    handleClick: () => navigate(`/app/project/${tenantGroupId}/environments`),
    isDisabled: false,
    isFetching: false,
  };
}

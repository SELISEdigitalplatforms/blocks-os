import { useNavigate } from "react-router";

export function useCreateProjectRedirect() {
  const navigate = useNavigate();
  return {
    handleClick: () => navigate("/app/create-project"),
    isDisabled: false,
    isFetching: false,
  };
}

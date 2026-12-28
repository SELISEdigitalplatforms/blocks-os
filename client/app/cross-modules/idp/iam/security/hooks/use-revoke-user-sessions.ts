import { useMutation, useQueryClient } from "@tanstack/react-query";
import { securityService } from "../services/security.service";

/** Signs one person out of all sessions; refreshes the same data as ending a single session. */
export const useRevokeUserSessions = (userId: string) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (reason: string) => securityService.revokeUserSessions(userId, reason),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["security-summary"] });
      queryClient.invalidateQueries({ queryKey: ["security-sessions"] });
      queryClient.invalidateQueries({ queryKey: ["session-details"] });
      queryClient.invalidateQueries({ queryKey: ["security-activities"] });
    },
  });
};

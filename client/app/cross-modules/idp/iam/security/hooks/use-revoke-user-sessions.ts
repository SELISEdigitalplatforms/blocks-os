import { useMutation, useQueryClient } from "@tanstack/react-query";
import { securityService } from "../services/security.service";

/** Signs one person out of all sessions; refreshes the same data as ending a single session. */
export const useRevokeUserSessions = (userId: string) => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (reason: string) => securityService.revokeUserSessions(userId, reason),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["security-summary"] });
      void queryClient.invalidateQueries({ queryKey: ["security-sessions"] });
      void queryClient.invalidateQueries({ queryKey: ["session-details"] });
      void queryClient.invalidateQueries({ queryKey: ["security-activities"] });
    },
  });
};
